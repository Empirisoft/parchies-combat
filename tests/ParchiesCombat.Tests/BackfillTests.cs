using System.Globalization;
using System.IO.Compression;
using ParchiesCombat;

namespace ParchiesCombat.Tests;

/// <summary>Backfill: rotated-out logs (plain and zipped), and the part of each night a file covers.</summary>
public sealed class BackfillTests : IDisposable
{
    readonly string _folder = Directory.CreateTempSubdirectory("parchies-backfill-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>A log line at this local time.</summary>
    static string Line(DateTime local, string text) =>
        $"[{local.ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture)}] {text}";

    static readonly DateTime NightStart = new(2026, 11, 20, 19, 0, 0, DateTimeKind.Local);

    /// <summary>Ten minutes of Bob hitting a gnoll, a hit every 10 seconds, from this local time.</summary>
    static List<string> Fight(DateTime from) =>
        Enumerable.Range(0, 60).Select(i => Line(from.AddSeconds(i * 10), $"Bob slashes a gnoll for {10 + i} points of damage.")).ToList();

    static long Unix(DateTime local) => new DateTimeOffset(local).ToUnixTimeSeconds();

    /// <summary>One raid night: 19:00 to 23:00 local on 20 Nov.</summary>
    static readonly RaidNight Night = new("2026-11-20", "Test raid", Unix(NightStart), Unix(NightStart.AddHours(4)));

    string Write(string name, IEnumerable<string> lines)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllLines(path, lines);
        return path;
    }

    string WriteZip(string name, string entryName, IEnumerable<string> lines)
    {
        var path = Path.Combine(_folder, name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using var writer = new StreamWriter(zip.CreateEntry(entryName).Open());
        foreach (var line in lines)
        {
            writer.WriteLine(line);
        }
        return path;
    }

    [Fact]
    public void Rotated_out_logs_are_found_oldest_first_and_copies_are_not()
    {
        Write("eqlog_Bob_pq.proj.txt", Fight(NightStart));
        Write("eqlog_Bob_pq.proj.2026-07-01.bak", Fight(NightStart));
        Write("eqlog_Bob_pq.proj.2026-07-01-2.bak.txt", Fight(NightStart));
        WriteZip("eqlog_Bob_pq.proj.2026-11-29.bak.zip", "eqlog_Bob_pq.proj.txt", Fight(NightStart));
        WriteZip("eqlog_Ann_pq.proj.2026-06-15.bak.zip", "eqlog_Ann_pq.proj.txt", Fight(NightStart));
        Write("eqlog_Bob_pq.proj - Copy.txt", Fight(NightStart));
        Write("eqlog_Bob_pq.proj.old.txt", Fight(NightStart));

        var archives = LogFile.ArchivesIn(_folder);
        Assert.Equal(
            ["eqlog_Ann_pq.proj.2026-06-15.bak.zip", "eqlog_Bob_pq.proj.2026-07-01.bak", "eqlog_Bob_pq.proj.2026-07-01-2.bak.txt", "eqlog_Bob_pq.proj.2026-11-29.bak.zip"],
            archives.Select(a => Path.GetFileName(a.Path)));
        Assert.Equal(["Ann", "Bob", "Bob", "Bob"], archives.Select(a => a.Character));
        Assert.Equal([1, 1, 2, 1], archives.Select(a => a.ArchivePart));

        // Live sending follows only the live log; backfill reads the rotated-out ones first, then the live one.
        Assert.Equal(["eqlog_Bob_pq.proj.txt"], LogFile.AllIn(_folder).Select(l => Path.GetFileName(l.Path)));
        var backfill = LogFile.ForBackfill(_folder);
        Assert.Equal(5, backfill.Count);
        Assert.Equal("eqlog_Bob_pq.proj.txt", Path.GetFileName(backfill[^1].Path));
    }

    [Fact]
    public void A_zipped_log_reads_the_same_as_plain_text()
    {
        var lines = Fight(NightStart);
        var plain = LogFile.Find(Write("eqlog_Bob_pq.proj.2026-11-28.bak", lines));
        var zipped = LogFile.Find(WriteZip("eqlog_Bob_pq.proj.2026-11-29.bak.zip", "eqlog_Bob_pq.proj.txt", lines));

        Assert.True(zipped.IsZip);
        Assert.Equal(plain.Lines(), zipped.Lines());
        var a = Backfill.Find(plain, [Night]);
        var b = Backfill.Find(zipped, [Night]);
        Assert.Equal(60, Assert.Single(b).Events.Count);
        Assert.Equal(a.Single().Events, b.Single().Events);
    }

    [Fact]
    public void A_file_covering_the_whole_night_sends_the_whole_window()
    {
        // The log starts before the night and ends after it.
        var lines = new List<string> { Line(NightStart.AddHours(-2), "You have entered The Plane of Knowledge.") };
        lines.AddRange(Fight(NightStart.AddHours(1)));
        lines.Add(Line(NightStart.AddHours(6), "You have entered The Plane of Knowledge."));

        var night = Assert.Single(Backfill.Find(LogFile.Find(Write("eqlog_Bob_pq.proj.txt", lines)), [Night]));
        Assert.Equal((Night.From, Night.To), (night.From, night.To));
    }

    [Fact]
    public void A_log_rotated_out_mid_raid_and_the_next_one_each_send_only_their_part()
    {
        var all = Fight(NightStart.AddHours(1));
        var before = all.Take(30).ToList();
        before.Insert(0, Line(NightStart.AddHours(-3), "You have entered The Plane of Knowledge."));
        var after = all.Skip(30).ToList();
        after.Add(Line(NightStart.AddHours(7), "You have entered The Plane of Knowledge."));

        var first = Assert.Single(Backfill.Find(LogFile.Find(WriteZip("eqlog_Bob_pq.proj.2026-11-20.bak.zip", "eqlog_Bob_pq.proj.txt", before)), [Night]));
        var second = Assert.Single(Backfill.Find(LogFile.Find(Write("eqlog_Bob_pq.proj.txt", after)), [Night]));

        // The rotated-out log covers the night's start up to its last line; the live log from its first line on.
        Assert.Equal(Night.From, first.From);
        Assert.Equal(first.Events[^1].Time + 1, first.To);
        Assert.Equal(second.Events[0].Time, second.From);
        Assert.Equal(Night.To, second.To);
        Assert.True(first.To <= second.From, "the two spans mustn't overlap, or the second upload would replace the first");
        Assert.Equal(60, first.Events.Count + second.Events.Count);
    }

    [Fact]
    public async Task Rotated_out_logs_sent_before_are_skipped_unless_again()
    {
        var home = Path.Combine(_folder, "home");
        Environment.SetEnvironmentVariable("PARCHIES_COMBAT_HOME", home);
        try
        {
            var archive = LogFile.Find(Write("eqlog_Bob_pq.proj.2026-11-29.bak.txt", Fight(NightStart)));
            var settings = new Settings();
            settings.SentArchives.Add($"{Path.GetFileName(archive.Path)}|{archive.Length}");
            Assert.True(Backfill.SentBefore(archive, settings));

            var skipped = await Backfill.RunAsync([archive], [Night], uploader: null, settings, again: false, _ => { });
            Assert.Equal((0, 1), (skipped.Logs, skipped.Skipped));

            var again = await Backfill.RunAsync([archive], [Night], uploader: null, settings, again: true, _ => { });
            Assert.Equal((1, 0, 60L), (again.Logs, again.Skipped, again.Events));

            // A file that has grown (a different size) isn't the one that was sent.
            File.AppendAllLines(archive.Path, [Line(NightStart.AddHours(2), "Bob slashes a gnoll for 99 points of damage.")]);
            Assert.False(Backfill.SentBefore(archive, settings));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PARCHIES_COMBAT_HOME", TestHome.Default);
        }
    }

    [Fact]
    public void Nothing_before_the_not_before_date_is_sent()
    {
        var events = Enumerable.Range(0, 10).Select(i => new CombatEvent { Time = 1000 + i * 10, Kind = "melee", Actor = "Bob", Target = "a gnoll", Amount = 5, Verb = "slashes" }).ToList();
        var body = new UploadBody { Logger = "Bob", From = 1000, To = 1100, Events = events };

        Assert.Same(body, Uploader.Cut(body, null));
        Assert.Same(body, Uploader.Cut(body, 900));
        Assert.Null(Uploader.Cut(body, 1100));

        var cut = Uploader.Cut(body, 1050)!;
        Assert.Equal(1050, cut.From);
        Assert.Equal(1100, cut.To);
        Assert.All(cut.Events, e => Assert.True(e.Time >= 1050));
        Assert.Equal(5, cut.Events.Count);
    }

    [Fact]
    public async Task A_backfill_keeps_to_the_not_before_date()
    {
        var home = Path.Combine(_folder, "home2");
        Environment.SetEnvironmentVariable("PARCHIES_COMBAT_HOME", home);
        try
        {
            var log = LogFile.Find(Write("eqlog_Bob_pq.proj.txt", Fight(NightStart)));
            var settings = new Settings { NotBefore = NightStart.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) };
            var after = await Backfill.RunAsync([log], [Night], uploader: null, settings, again: false, _ => { });
            Assert.Equal(0, after.Events);

            settings.NotBefore = NightStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var same = await Backfill.RunAsync([log], [Night], uploader: null, settings, again: false, _ => { });
            Assert.Equal(60, same.Events);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PARCHIES_COMBAT_HOME", TestHome.Default);
        }
    }
}
