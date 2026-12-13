using System.Text;

namespace ParchiesCombat;

/// <summary>
/// Sends new combat as you play. Watches every log in your EverQuest folder (or one log file), reads what
/// EverQuest adds, and sends it every so often. Swap characters and it follows: each character's log is sent as
/// that character's. Only what is written after it starts is sent; send earlier combat with an upload.
/// Unless "share my zone" is off, it also tells the site which zone each character you're playing is in: as you
/// zone, and every minute or so while their log is being written to (see <see cref="PlayingFor"/>).
/// With Zeal, the raid you're in is sent too (see <see cref="RaidSharer"/>).
/// </summary>
public sealed class LogWatcher(string path, Uploader uploader, TimeSpan every, Action<string> report)
{
    /// <summary>One log being followed.</summary>
    sealed class Tail(LogFile log, long position)
    {
        public LogFile Log { get; } = log;
        public LogParser Parser { get; } = new(log.Character);
        public long Position { get; set; } = position;
        public string Partial { get; set; } = "";
        public List<CombatEvent> Pending { get; } = [];

        /// <summary>The start of the span not sent yet; null until a line has been read.</summary>
        public long? SpanFrom { get; set; }

        public long LastLineTime { get; set; }

        /// <summary>The site refused this character's log (not one of your characters): it isn't sent again.</summary>
        public bool Refused { get; set; }

        /// <summary>The zone the log last said they entered, and when (Unix seconds UTC).</summary>
        public string? Zone { get; set; }

        public long ZoneSince { get; set; }

        /// <summary>The zone last sent to the site, and when it was sent (Unix seconds UTC).</summary>
        public string? SentZone { get; set; }

        public long SentAt { get; set; }
    }

    /// <summary>How often the zone is sent again while you're playing, so the site knows you're still there.</summary>
    public static readonly TimeSpan ZoneEvery = TimeSpan.FromSeconds(60);

    /// <summary>
    /// A log with no line for this long isn't being played: its zone stops being sent, and the site soon stops
    /// showing it. EverQuest writes something every few minutes even when nothing much is happening.
    /// </summary>
    public static readonly TimeSpan PlayingFor = TimeSpan.FromMinutes(30);

    /// <summary>How far back from a log's end to look for the zone you're in when it starts: 64 MB.</summary>
    const long LookBackBytes = 64L * 1024 * 1024;

    /// <summary>The site doesn't take zones (an older Parchies): not asked again until a restart.</summary>
    bool _noZones;

    readonly Dictionary<string, Tail> _tails = new(StringComparer.OrdinalIgnoreCase);
    bool _started;

    /// <summary>Events sent since it started.</summary>
    public long EventsSent { get; private set; }

    /// <summary>When something was last sent.</summary>
    public DateTime? LastSentUtc { get; private set; }

    /// <summary>The characters whose logs have had combat since it started.</summary>
    public IReadOnlyList<string> Characters => _tails.Values.Where(t => t.SpanFrom != null).Select(t => t.Log.Character).ToList();

    /// <summary>
    /// Runs until stop is cancelled, then sends what is left and returns. Throws a UserError if the site turns
    /// the key down (nothing more can be sent with it).
    /// </summary>
    public async Task RunAsync(CancellationToken stop)
    {
        var nextSend = DateTime.UtcNow + every;
        using var raids = new RaidSharer(uploader, report);
        while (true)
        {
            var stopping = stop.IsCancellationRequested;
            Discover();
            foreach (var tail in _tails.Values)
            {
                Read(tail);
            }
            await ShareZonesAsync();
            if (!stopping)
            {
                await raids.PollAsync();
            }

            if (DateTime.UtcNow >= nextSend || stopping)
            {
                foreach (var tail in _tails.Values.Where(t => !t.Refused))
                {
                    await SendAsync(tail, stopping);
                }
                nextSend = DateTime.UtcNow + every;
            }

            if (stopping)
            {
                var unsent = _tails.Values.Where(t => !t.Refused).Sum(t => t.Pending.Count);
                if (unsent > 0)
                {
                    report($"Stopped with {unsent:N0} events unsent: send them later with an upload of the last few hours.");
                }
                return;
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), stop);
            }
            catch (TaskCanceledException)
            {
                // Stopping: one more pass to send what's left.
            }
        }
    }

    /// <summary>Finds the logs to follow: a log there at the start is read from its end, a new one from its start.</summary>
    void Discover()
    {
        var logs = LogFile.AllAt(path);
        foreach (var log in logs.Where(l => !_tails.ContainsKey(l.Path)))
        {
            var length = new FileInfo(log.Path).Length;
            var tail = new Tail(log, _started ? 0 : length);
            _tails[log.Path] = tail;
            if (!_started && uploader.ShareZone)
            {
                // Read from its end: where were they when the app started?
                var (zone, since, lastLine) = LookBack(log, tail.Parser, length, LookBackBytes);
                (tail.Zone, tail.ZoneSince, tail.LastLineTime) = (zone, since, lastLine);
            }
            if (_started)
            {
                report($"Found a new log: {log.Character}.");
            }
        }
        _started = true;
    }

    static void Read(Tail tail)
    {
        long length;
        try
        {
            length = new FileInfo(tail.Log.Path).Length;
        }
        catch (IOException)
        {
            return;
        }
        if (length < tail.Position)
        {
            tail.Position = 0; // the log was cleared or replaced
            tail.Partial = "";
        }
        if (length == tail.Position)
        {
            return;
        }

        byte[] bytes;
        using (var stream = tail.Log.OpenShared())
        {
            stream.Seek(tail.Position, SeekOrigin.Begin);
            bytes = new byte[length - tail.Position];
            stream.ReadExactly(bytes);
        }
        tail.Position = length;

        var lines = (tail.Partial + Encoding.Latin1.GetString(bytes)).Split('\n');
        tail.Partial = lines[^1]; // a line EverQuest hasn't finished writing yet
        foreach (var raw in lines[..^1])
        {
            var line = raw.TrimEnd('\r');
            if (tail.Parser.TimeOf(line) is { } t)
            {
                tail.LastLineTime = Math.Max(tail.LastLineTime, t);
                tail.SpanFrom ??= t;
            }
            if (tail.Parser.Parse(line) is { } e)
            {
                tail.Pending.Add(e);
                if (e.Kind == EventKind.Zone)
                {
                    (tail.Zone, tail.ZoneSince) = (e.Other, e.Time);
                }
            }
        }
    }

    /// <summary>
    /// The zone a log last says its character entered (and when), and the time of its last line, reading back from
    /// <paramref name="end"/> at most <paramref name="maxBytes"/>. Zone is null if none is found that far back.
    /// </summary>
    public static (string? Zone, long ZoneSince, long LastLine) LookBack(LogFile log, LogParser parser, long end, long maxBytes)
    {
        long lastLine = 0;
        try
        {
            using var stream = log.OpenShared();
            var start = Math.Max(0, end - maxBytes);
            var position = end;
            var carry = ""; // the start of a line whose beginning is in the next chunk back
            while (position > start)
            {
                var size = (int)Math.Min(256 * 1024, position - start);
                position -= size;
                var bytes = new byte[size];
                stream.Seek(position, SeekOrigin.Begin);
                stream.ReadExactly(bytes);
                var lines = (Encoding.Latin1.GetString(bytes) + carry).Split('\n');
                // The first piece may be the end of a line that started further back: keep it for the next chunk.
                var first = position > start ? 1 : 0;
                carry = first == 1 ? lines[0] : "";
                for (var i = lines.Length - 1; i >= first; i--)
                {
                    var line = lines[i].TrimEnd('\r');
                    if (lastLine == 0 && parser.TimeOf(line) is { } t)
                    {
                        lastLine = t;
                    }
                    if (parser.Parse(line) is { Kind: EventKind.Zone } zone)
                    {
                        return (zone.Other, zone.Time, Math.Max(lastLine, zone.Time));
                    }
                }
            }
        }
        catch (IOException)
        {
            // The log can't be read just now: the zone will be known when they next zone.
        }
        return (null, 0, lastLine);
    }

    /// <summary>Tells the site the zone of each character being played, when it changes and every minute or so.</summary>
    async Task ShareZonesAsync()
    {
        if (!uploader.ShareZone || _noZones)
        {
            return;
        }
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach (var tail in _tails.Values.Where(t => !t.Refused && t.Zone != null))
        {
            var playing = now - tail.LastLineTime <= PlayingFor.TotalSeconds;
            var due = tail.Zone != tail.SentZone || now - tail.SentAt >= ZoneEvery.TotalSeconds;
            if (!playing || !due)
            {
                continue;
            }
            // Counted as sent even if it fails, so a site that's down isn't asked every two seconds.
            var changed = tail.Zone != tail.SentZone;
            (tail.SentZone, tail.SentAt) = (tail.Zone, now);
            try
            {
                await uploader.SendLocationAsync(tail.Log.Character, tail.Zone!, tail.ZoneSince, tail.LastLineTime, CancellationToken.None);
                if (changed)
                {
                    report($"{tail.Log.Character} is in {tail.Zone}.");
                }
            }
            catch (UserError ex) when (ex.StatusCode == 404)
            {
                _noZones = true;
                report("This Parchies doesn't take zones yet: only combat is sent.");
                return;
            }
            catch (UserError ex) when (ex.StatusCode == 403)
            {
                tail.Refused = true;
                report($"Not sending {tail.Log.Character}'s log: {ex.Message}");
            }
            catch (UserError ex)
            {
                if (changed)
                {
                    report($"{tail.Log.Character}'s zone wasn't sent ({ex.Message}). Will try again.");
                }
            }
        }
    }

    async Task SendAsync(Tail tail, bool stopping)
    {
        if (tail.SpanFrom == null)
        {
            return;
        }
        // A second is complete once a later one has started; when stopping, everything is.
        var cutoff = stopping ? tail.LastLineTime + 1 : tail.LastLineTime;
        var ready = tail.Pending.Where(e => e.Time < cutoff).ToList();
        if (cutoff <= tail.SpanFrom || ready.Count == 0)
        {
            return;
        }

        try
        {
            foreach (var body in Uploader.Split(tail.Log, tail.SpanFrom.Value, cutoff, ready))
            {
                await uploader.SendAsync(body, CancellationToken.None);
                EventsSent += body.Events.Count;
                LastSentUtc = DateTime.UtcNow;
                report($"Sent {body.Events.Count:N0} events from {tail.Log.Character}'s log.");
            }
            tail.Pending.RemoveAll(e => e.Time < cutoff);
            tail.SpanFrom = cutoff;
        }
        catch (UserError ex) when (ex.StatusCode == 401)
        {
            throw; // the key is wrong or turned off: nothing can be sent
        }
        catch (UserError ex) when (ex.StatusCode == 403)
        {
            tail.Refused = true;
            tail.Pending.Clear();
            report($"Not sending {tail.Log.Character}'s log: {ex.Message}");
        }
        catch (UserError ex)
        {
            report($"Not sent ({ex.Message}). Will try again.");
        }
    }
}
