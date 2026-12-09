using System.Text;
using System.Text.RegularExpressions;

namespace ParchiesCombat;

/// <summary>An EverQuest log file: eqlog_Name_server.txt.</summary>
public sealed partial class LogFile
{
    // A live log: eqlog_Name_server.txt, the server a word or two joined by a dot ("pq.proj"). Copies and backups
    // ("eqlog_Name_pq.proj - Copy.txt", "eqlog_Name_pq.proj.old.txt") don't match, so a folder's copies are left alone.
    [GeneratedRegex(@"^eqlog_(?<name>[A-Za-z`]+)_(?<server>[A-Za-z0-9]+(?:\.[A-Za-z0-9]+)?)\.txt$", RegexOptions.IgnoreCase)]
    private static partial Regex FileName();

    // A log file someone picked themselves may be a renamed copy ("eqlog_Name_pq.proj-big.txt"): the name is enough.
    [GeneratedRegex(@"^eqlog_(?<name>[A-Za-z`]+)_(?<server>[^\\/]*?)\.txt$", RegexOptions.IgnoreCase)]
    private static partial Regex ChosenFileName();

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
            var folder = path;
            var logs = AllIn(path)
                .Where(l => character == null || string.Equals(l.Character, character, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (logs.Count == 0)
            {
                throw new UserError(character == null
                    ? $"There are no EverQuest logs (eqlog_Name_server.txt) in {folder}. Turn logging on in game with /log on."
                    : $"There is no log for {character} in {folder}.");
            }
            return logs[0];
        }

        if (!File.Exists(path))
        {
            throw new UserError($"Can't find {path}.");
        }
        return TryOpen(path, chosen: true) ?? throw new UserError($"{System.IO.Path.GetFileName(path)} isn't named like an EverQuest log (eqlog_Name_server.txt).");
    }

    /// <summary>
    /// Every live EverQuest log in the folder and its Logs folder (the game writes to either, depending on the
    /// client), most recently written first. Copies and backups of logs are left out.
    /// </summary>
    public static List<LogFile> AllIn(string everQuestFolder)
    {
        if (!Directory.Exists(everQuestFolder))
        {
            return [];
        }
        return new[] { everQuestFolder, System.IO.Path.Combine(everQuestFolder, "Logs") }
            .Where(Directory.Exists)
            .SelectMany(f => new DirectoryInfo(f).GetFiles("eqlog_*.txt"))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Select(f => TryOpen(f.FullName))
            .OfType<LogFile>()
            .ToList();
    }

    /// <summary>The logs at a path: just that one for a log file, every live log for a folder.</summary>
    public static List<LogFile> AllAt(string path) => File.Exists(path) ? [Find(path)] : AllIn(path);

    /// <summary>When EverQuest last wrote to this log.</summary>
    public DateTime LastWrittenUtc => File.GetLastWriteTimeUtc(Path);

    static LogFile? TryOpen(string path, bool chosen = false)
    {
        var m = (chosen ? ChosenFileName() : FileName()).Match(System.IO.Path.GetFileName(path));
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
/// <param name="statusCode">The site's HTTP status, when the problem is the site's answer to an upload.</param>
public sealed class UserError(string message, int? statusCode = null) : Exception(message)
{
    public int? StatusCode { get; } = statusCode;
}
