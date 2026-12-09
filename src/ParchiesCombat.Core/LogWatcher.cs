using System.Text;

namespace ParchiesCombat;

/// <summary>
/// Sends new combat as you play. Watches every log in your EverQuest folder (or one log file), reads what
/// EverQuest adds, and sends it every so often. Swap characters and it follows: each character's log is sent as
/// that character's. Only what is written after it starts is sent; send earlier combat with an upload.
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
    }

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
        while (true)
        {
            var stopping = stop.IsCancellationRequested;
            Discover();
            foreach (var tail in _tails.Values)
            {
                Read(tail);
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
            _tails[log.Path] = new Tail(log, _started ? 0 : length);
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
