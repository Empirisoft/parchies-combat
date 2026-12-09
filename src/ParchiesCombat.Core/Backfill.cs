using System.Text;
using System.Text.Json.Serialization;

namespace ParchiesCombat;

/// <summary>A raid night, as the site lists them: its US Eastern date, names, and window (Unix seconds UTC).</summary>
public sealed record RaidNight(
    [property: JsonPropertyName("date")] string Date,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("from")] long From,
    [property: JsonPropertyName("to")] long To);

/// <summary>
/// What one log had for one raid night. From and To (Unix seconds UTC) are the part of the night the file covers:
/// the whole night, unless the file starts or ends during it (a log rotated out mid-raid), so that a rotated-out log
/// and the live log can each send their part of the same night without one replacing the other.
/// </summary>
public sealed record NightCombat(RaidNight Night, LogFile Log, List<CombatEvent> Events, long From, long To);

/// <summary>How a backfill went.</summary>
/// <param name="Skipped">Rotated-out logs left alone because they had been sent before.</param>
/// <param name="Earliest">The time of the earliest event sent (or, in a preview, that would be sent), Unix seconds UTC.</param>
public sealed record BackfillResult(int Logs, int Skipped, int Nights, long Events, long? Earliest);

/// <summary>
/// Sends past raids: the combat in your logs inside the site's raid-night windows, one upload per night per
/// file. Nothing outside those windows is read into an upload. Sending a night again replaces it, so backfilling
/// twice is harmless. Old logs rotated out by a log tool (eqlog_Name_pq.proj.2026-11-29.bak.zip) are read too, and
/// remembered once sent, so the next backfill skips them.
/// </summary>
public static class Backfill
{
    /// <summary>
    /// Reads a log once and returns its combat for each raid night it has any for, oldest first. The nights
    /// must be sorted by From and not overlap (as the site sends them).
    /// </summary>
    public static List<NightCombat> Find(LogFile log, IReadOnlyList<RaidNight> nights, CancellationToken cancel = default)
    {
        var found = new Dictionary<RaidNight, (List<CombatEvent> Events, long First, long Last)>();
        if (nights.Count == 0)
        {
            return [];
        }
        var starts = nights.Select(n => n.From).ToArray();
        var parser = new LogParser(log.Character);
        long? fileFirst = null, fileLast = null;

        var count = 0;
        foreach (var line in log.Lines())
        {
            if (++count % 100_000 == 0)
            {
                cancel.ThrowIfCancellationRequested();
            }
            var time = parser.TimeOf(line);
            if (time == null)
            {
                continue;
            }
            fileFirst ??= time;
            fileLast = time;

            // The last night starting at or before this line, if the line is inside it.
            var i = Array.BinarySearch(starts, time.Value);
            if (i < 0)
            {
                i = ~i - 1;
            }
            if (i < 0 || time.Value >= nights[i].To)
            {
                continue;
            }

            var night = nights[i];
            var e = parser.Parse(line);
            if (!found.TryGetValue(night, out var seen))
            {
                if (e == null)
                {
                    continue;
                }
                seen = ([], time.Value, time.Value);
            }
            if (e != null)
            {
                seen.Events.Add(e);
            }
            found[night] = seen with { Last = time.Value };
        }

        // The part of each night the file covers: from the night's start, unless the file begins during the night;
        // to its end, unless the file ends during it.
        return found
            .Select(f => new NightCombat(f.Key, log, f.Value.Events,
                fileFirst <= f.Key.From ? f.Key.From : f.Value.First,
                fileLast >= f.Key.To - 1 ? f.Key.To : f.Value.Last + 1))
            .OrderBy(n => n.Night.From)
            .ToList();
    }

    /// <summary>The key a sent rotated-out log is remembered by: its name and size.</summary>
    static string Remembered(LogFile log) => $"{System.IO.Path.GetFileName(log.Path)}|{log.Length}";

    /// <summary>Whether this rotated-out log was sent in full by an earlier backfill.</summary>
    public static bool SentBefore(LogFile log, Settings settings) => log.IsArchive && settings.SentArchives.Contains(Remembered(log));

    /// <summary>
    /// Reads each log in turn and sends its raid nights before reading the next, so even several big logs never
    /// sit in memory at once. With no uploader, it only reads and reports (a preview). Rotated-out logs sent before
    /// are skipped unless <paramref name="again"/>; once one is sent in full it is remembered in the settings. A log
    /// the site refuses (not one of your characters) is skipped with a message, with that character's other logs; a
    /// refused key stops it.
    /// </summary>
    public static async Task<BackfillResult> RunAsync(
        IReadOnlyList<LogFile> logs,
        IReadOnlyList<RaidNight> nights,
        Uploader? uploader,
        Settings settings,
        bool again,
        Action<string> report,
        CancellationToken cancel = default)
    {
        // Nights wholly before the "don't send before" date aren't even read (the uploader would drop them anyway).
        var cutoff = uploader?.NotBefore ?? settings.NotBeforeUnix;
        if (cutoff is { } c)
        {
            nights = nights.Where(n => n.To > c).ToList();
        }
        int read = 0, skipped = 0, nightCount = 0;
        long events = 0;
        long? earliest = null;
        void Saw(IEnumerable<CombatEvent> sent)
        {
            foreach (var e in sent)
            {
                if (earliest == null || e.Time < earliest)
                {
                    earliest = e.Time;
                }
            }
        }
        var refused = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var log in logs)
        {
            cancel.ThrowIfCancellationRequested();
            var name = System.IO.Path.GetFileName(log.Path);
            if (refused.Contains(log.Character))
            {
                continue;
            }
            if (!again && SentBefore(log, settings))
            {
                skipped++;
                continue;
            }

            report($"Reading {name} ({log.Length / 1_048_576.0:N0} MB{(log.IsZip ? ", zipped" : "")})…");
            var found = await Task.Run(() => Find(log, nights, cancel), cancel);
            read++;
            var logEvents = found.Sum(n => n.Events.Count);
            report($"{name}: {found.Count} raid nights, {logEvents:N0} events.");
            if (uploader == null)
            {
                if (cutoff is { } c2)
                {
                    foreach (var night in found)
                    {
                        night.Events.RemoveAll(e => e.Time < c2);
                    }
                    logEvents = found.Sum(n => n.Events.Count);
                }
                foreach (var night in found)
                {
                    Saw(night.Events);
                    report($"  {night.Night.Date}  {night.Events.Count,9:N0}  {night.Night.Name}");
                }
                nightCount += found.Count;
                events += logEvents;
                continue;
            }

            try
            {
                foreach (var night in found)
                {
                    cancel.ThrowIfCancellationRequested();
                    foreach (var body in Uploader.Split(log, night.From, night.To, night.Events))
                    {
                        // Only what keeps to the "don't send before" date goes (SendAsync makes the same cut).
                        if (Uploader.Cut(body, uploader.NotBefore) is not { } kept)
                        {
                            continue;
                        }
                        await uploader.SendAsync(kept, cancel);
                        events += kept.Events.Count;
                        Saw(kept.Events);
                    }
                    nightCount++;
                    report($"Sent {night.Night.Date} ({night.Night.Name}): {night.Events.Count:N0} events from {log.Character}'s log.");
                }
            }
            catch (UserError ex) when (ex.StatusCode == 403)
            {
                refused.Add(log.Character);
                report($"Not sending {log.Character}'s logs: {ex.Message}");
                continue;
            }

            if (log.IsArchive && !settings.SentArchives.Contains(Remembered(log)))
            {
                settings.SentArchives.Add(Remembered(log));
                settings.Save();
            }
        }
        return new BackfillResult(read, skipped, nightCount, events, earliest);
    }
}
