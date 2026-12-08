using System.Text;
using System.Text.RegularExpressions;

namespace ParchiesCombat;

/// <summary>An EverQuest log file: eqlog_Name_server.txt.</summary>
public sealed partial class LogFile
{
    [GeneratedRegex(@"^eqlog_(?<name>[A-Za-z`]+)_(?<server>[^\\/]+)\.txt$", RegexOptions.IgnoreCase)]
    private static partial Regex FileName();

    public string Path { get; }

    /// <summary>The character whose log it is.</summary>
    public string Character { get; }

    /// <summary>The server part of the name, e.g. "pq.proj".</summary>
    public string Server { get; }

    LogFile(string path, string character, string server)
    {
        Path = path;
        Character = character;
        Server = server;
    }

    /// <summary>
    /// The log at this path. The path can also be an EverQuest folder (or its Logs folder): then it is the log
    /// written to most recently, or the one for the named character.
    /// </summary>
    public static LogFile Find(string path, string? character = null)
    {
        if (Directory.Exists(path))
        {
            var folder = Directory.Exists(System.IO.Path.Combine(path, "Logs")) ? System.IO.Path.Combine(path, "Logs") : path;
            var logs = new DirectoryInfo(folder).GetFiles("eqlog_*.txt")
                .Select(f => (File: f, Log: TryOpen(f.FullName)))
                .Where(x => x.Log != null && (character == null || string.Equals(x.Log.Character, character, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(x => x.File.LastWriteTimeUtc)
                .ToList();
            if (logs.Count == 0)
            {
                throw new UserError(character == null
                    ? $"There are no EverQuest logs (eqlog_Name_server.txt) in {folder}. Turn logging on in game with /log on."
                    : $"There is no log for {character} in {folder}.");
            }
            return logs[0].Log!;
        }

        if (!File.Exists(path))
        {
            throw new UserError($"Can't find {path}.");
        }
        return TryOpen(path) ?? throw new UserError($"{System.IO.Path.GetFileName(path)} isn't named like an EverQuest log (eqlog_Name_server.txt).");
    }

    static LogFile? TryOpen(string path)
    {
        var m = FileName().Match(System.IO.Path.GetFileName(path));
        return m.Success ? new LogFile(System.IO.Path.GetFullPath(path), Capitalised(m.Groups["name"].Value), m.Groups["server"].Value) : null;
    }

    static string Capitalised(string name) => name.Length == 0 ? name : char.ToUpperInvariant(name[0]) + name[1..].ToLowerInvariant();

    /// <summary>Opens the log for reading while EverQuest keeps writing to it.</summary>
    public FileStream OpenShared() => new(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    /// <summary>
    /// Reads the whole log and keeps the combat events from <paramref name="fromUtc"/> (included) to
    /// <paramref name="toUtc"/> (not included). Also counts the lines read, so the summary can say how much was
    /// left out.
    /// </summary>
    public ReadResult Read(long fromUtc, long toUtc)
    {
        var parser = new LogParser(Character);
        var events = new List<CombatEvent>();
        long linesInSpan = 0;
        long? lastTime = null;

        using var stream = OpenShared();
        using var reader = new StreamReader(stream, Encoding.Latin1);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            var time = parser.TimeOf(line);
            if (time == null || time < fromUtc || time >= toUtc)
            {
                continue;
            }
            linesInSpan++;
            lastTime = time;
            var e = parser.Parse(line);
            if (e != null)
            {
                events.Add(e);
            }
        }
        return new ReadResult(events, linesInSpan, lastTime);
    }
}

/// <param name="LinesInSpan">Every line in the time span, combat or not.</param>
/// <param name="LastTime">The time of the last line in the span.</param>
public sealed record ReadResult(List<CombatEvent> Events, long LinesInSpan, long? LastTime);

/// <summary>A problem to tell the person about in plain words, without a stack trace.</summary>
public sealed class UserError(string message) : Exception(message);
