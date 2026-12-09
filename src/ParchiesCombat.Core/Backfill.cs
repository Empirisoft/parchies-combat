using System.Text;
using System.Text.Json.Serialization;

namespace ParchiesCombat;

/// <summary>A raid night, as the site lists them: its US Eastern date, names, and window (Unix seconds UTC).</summary>
public sealed record RaidNight(
    [property: JsonPropertyName("date")] string Date,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("from")] long From,
    [property: JsonPropertyName("to")] long To);

/// <summary>What one log had for one raid night.</summary>
public sealed record NightCombat(RaidNight Night, LogFile Log, List<CombatEvent> Events);

/// <summary>
/// Sends past raids: the combat in your logs inside the site's raid-night windows, one upload per night per
/// character. Nothing outside those windows is read into an upload. Sending a night again replaces it, so
/// backfilling twice is harmless.
/// </summary>
public static class Backfill
{
    /// <summary>
    /// Reads a log once and returns its combat for each raid night it has any for, oldest first. The nights
    /// must be sorted by From and not overlap (as the site sends them).
    /// </summary>
    public static List<NightCombat> Find(LogFile log, IReadOnlyList<RaidNight> nights, CancellationToken cancel = default)
    {
        var found = new Dictionary<RaidNight, List<CombatEvent>>();
        if (nights.Count == 0)
        {
            return [];
        }
        var starts = nights.Select(n => n.From).ToArray();
        var parser = new LogParser(log.Character);

        using var stream = log.OpenShared();
        using var reader = new StreamReader(stream, Encoding.Latin1);
        string? line;
        var count = 0;
        while ((line = reader.ReadLine()) != null)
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

            if (parser.Parse(line) is { } e)
            {
                if (!found.TryGetValue(nights[i], out var events))
                {
                    found[nights[i]] = events = [];
                }
                events.Add(e);
            }
        }

        return found.Select(f => new NightCombat(f.Key, log, f.Value)).OrderBy(n => n.Night.From).ToList();
    }

    /// <summary>
    /// Sends each night's combat. A log the site refuses (not one of your characters) is skipped with a message;
    /// a refused key stops it. Returns the number of events sent.
    /// </summary>
    public static async Task<long> SendAsync(IEnumerable<NightCombat> nights, Uploader uploader, Action<string> report, CancellationToken cancel = default)
    {
        long sent = 0;
        var refused = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var night in nights)
        {
            cancel.ThrowIfCancellationRequested();
            if (refused.Contains(night.Log.Character))
            {
                continue;
            }
            try
            {
                foreach (var body in Uploader.Split(night.Log, night.Night.From, night.Night.To, night.Events))
                {
                    await uploader.SendAsync(body, cancel);
                    sent += body.Events.Count;
                }
                report($"Sent {night.Night.Date} ({night.Night.Name}): {night.Events.Count:N0} events from {night.Log.Character}'s log.");
            }
            catch (UserError ex) when (ex.StatusCode == 403)
            {
                refused.Add(night.Log.Character);
                report($"Not sending {night.Log.Character}'s log: {ex.Message}");
            }
        }
        return sent;
    }
}
