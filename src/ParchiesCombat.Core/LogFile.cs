using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace ParchiesCombat;

/// <summary>
/// An EverQuest log file: eqlog_Name_server.txt, or an old one a log tool such as PQ Companion has rotated out
/// (eqlog_Name_server.2026-11-29.bak, .bak.txt or .bak.zip).
/// </summary>
public sealed partial class LogFile
{
    // A live log: eqlog_Name_server.txt, the server a word or two joined by a dot ("pq.proj"). Copies and backups
    // ("eqlog_Name_pq.proj - Copy.txt", "eqlog_Name_pq.proj.old.txt") don't match, so a folder's copies are left alone.
    [GeneratedRegex(@"^eqlog_(?<name>[A-Za-z`]+)_(?<server>[A-Za-z0-9]+(?:\.[A-Za-z0-9]+)?)\.txt$", RegexOptions.IgnoreCase)]
    private static partial Regex FileName();

    // A log file someone picked themselves may be a renamed copy ("eqlog_Name_pq.proj-big.txt"): the name is enough.
    [GeneratedRegex(@"^eqlog_(?<name>[A-Za-z`]+)_(?<server>[^\\/]*?)\.txt$", RegexOptions.IgnoreCase)]
    private static partial Regex ChosenFileName();

    // A rotated-out log: eqlog_Name_pq.proj.2026-11-29.bak, with -2 and so on for more than one a day, as plain
    // text (.bak or .bak.txt) or zipped (.bak.zip, holding the log itself).
    [GeneratedRegex(@"^eqlog_(?<name>[A-Za-z`]+)_(?<server>[A-Za-z0-9]+(?:\.[A-Za-z0-9]+)?)\.(?<date>\d{4}-\d\d-\d\d)(?:-(?<part>\d+))?\.bak(?:\.(?<ext>zip|txt))?$", RegexOptions.IgnoreCase)]
    private static partial Regex ArchiveName();

    public string Path { get; }

    /// <summary>The character whose log it is.</summary>
    public string Character { get; }

    /// <summary>The server part of the name, e.g. "pq.proj".</summary>
    public string Server { get; }

    /// <summary>For a rotated-out log, the date in its name (yyyy-MM-dd); null for a live log.</summary>
    public string? ArchiveDate { get; }

    /// <summary>For a rotated-out log, its number that day: 1, then 2 for "-2" and so on.</summary>
    public int ArchivePart { get; }

    /// <summary>A log rotated out by a log tool: read by backfill, never followed live.</summary>
    public bool IsArchive => ArchiveDate != null;

    public bool IsZip => Path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    /// <summary>Its size on disk, in bytes.</summary>
    public long Length => new FileInfo(Path).Length;

    LogFile(string path, string character, string server, string? archiveDate = null, int archivePart = 0)
    {
        Path = path;
        Character = character;
        Server = server;
        ArchiveDate = archiveDate;
        ArchivePart = archivePart;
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
            .Where(l => !l.IsArchive)
            .ToList();
    }

    /// <summary>The logs at a path: just that one for a log file, every live log for a folder.</summary>
    public static List<LogFile> AllAt(string path) => File.Exists(path) ? [Find(path)] : AllIn(path);

    /// <summary>
    /// Every rotated-out log in the folder and its Logs folder, oldest first (by the date in the name, then its
    /// number that day).
    /// </summary>
    public static List<LogFile> ArchivesIn(string everQuestFolder)
    {
        if (!Directory.Exists(everQuestFolder))
        {
            return [];
        }
        return new[] { everQuestFolder, System.IO.Path.Combine(everQuestFolder, "Logs") }
            .Where(Directory.Exists)
            .SelectMany(f => new DirectoryInfo(f).GetFiles("eqlog_*.bak*"))
            .Select(f => TryOpen(f.FullName))
            .OfType<LogFile>()
            .Where(l => l.IsArchive)
            .OrderBy(l => l.ArchiveDate, StringComparer.Ordinal)
            .ThenBy(l => l.ArchivePart)
            .ThenBy(l => l.Character, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// What a backfill reads at a path: that one file, or for a folder its rotated-out logs (oldest first) and
    /// then its live logs, so the most recent copy of any stretch of time is sent last.
    /// </summary>
    public static List<LogFile> ForBackfill(string path) =>
        File.Exists(path) ? [Find(path)] : [.. ArchivesIn(path), .. AllIn(path).OrderBy(l => l.LastWrittenUtc)];

    /// <summary>When EverQuest last wrote to this log.</summary>
    public DateTime LastWrittenUtc => File.GetLastWriteTimeUtc(Path);

    static LogFile? TryOpen(string path, bool chosen = false)
    {
        var archive = ArchiveName().Match(System.IO.Path.GetFileName(path));
        if (archive.Success)
        {
            return new LogFile(System.IO.Path.GetFullPath(path), Capitalised(archive.Groups["name"].Value), archive.Groups["server"].Value,
                archive.Groups["date"].Value, archive.Groups["part"].Success ? int.Parse(archive.Groups["part"].Value, System.Globalization.CultureInfo.InvariantCulture) : 1);
        }
        var m = (chosen ? ChosenFileName() : FileName()).Match(System.IO.Path.GetFileName(path));
        return m.Success ? new LogFile(System.IO.Path.GetFullPath(path), Capitalised(m.Groups["name"].Value), m.Groups["server"].Value) : null;
    }

    static string Capitalised(string name) => name.Length == 0 ? name : char.ToUpperInvariant(name[0]) + name[1..].ToLowerInvariant();

    /// <summary>Opens the log for reading while EverQuest keeps writing to it.</summary>
    public FileStream OpenShared() => new(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    /// <summary>
    /// The log's lines, start to end. A zipped log is read straight out of the zip, never unpacked to disk: the
    /// log inside is its biggest .txt (there is normally just the one).
    /// </summary>
    public IEnumerable<string> Lines()
    {
        if (!IsZip)
        {
            using var stream = OpenShared();
            using var reader = new StreamReader(stream, Encoding.Latin1);
            while (reader.ReadLine() is { } line)
            {
                yield return line;
            }
            yield break;
        }

        using var zip = ZipFile.OpenRead(Path);
        var entry = zip.Entries
            .Where(e => e.FullName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            .MaxBy(e => e.Length)
            ?? throw new UserError($"{System.IO.Path.GetFileName(Path)} has no log in it.");
        using var entryStream = entry.Open();
        using var entryReader = new StreamReader(entryStream, Encoding.Latin1);
        while (entryReader.ReadLine() is { } line)
        {
            yield return line;
        }
    }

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

        foreach (var line in Lines())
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
