using ParchiesCombat;

namespace ParchiesCombat.Tests;

/// <summary>Zone lines: read whole (apostrophes too), never chat, left out with "share my zone" off, and found at start-up.</summary>
public sealed class ZoneTests : IDisposable
{
    readonly LogParser _parser = new("Hogfather", TimeZoneInfo.Utc);
    readonly string _folder = Path.Combine(Path.GetTempPath(), "parchies-zone-tests-" + Guid.NewGuid().ToString("N"));

    const string Stamp = "[Tue Oct 01 10:25:22 2024] ";
    const long StampTime = 1727778322;

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("You have entered Nagafen's Lair.", "Nagafen's Lair")]
    [InlineData("You have entered Torment, the Plane of Pain.", "Torment, the Plane of Pain")]
    [InlineData("You have entered Plane of Hate (Instanced).", "Plane of Hate (Instanced)")]
    [InlineData("You have entered Neriak - Commons.", "Neriak - Commons")]
    public void Zone_names_are_read_whole(string line, string zone)
    {
        var e = _parser.Parse(Stamp + line)!;
        Assert.Equal((EventKind.Zone, "Hogfather", zone, StampTime), (e.Kind, e.Actor, e.Other, e.Time));
    }

    [Theory]
    [InlineData("You have entered an area where levitation effects do not function.")]
    [InlineData("You have entered an Arena (PvP) area.")]
    [InlineData("You have entered \"my secret\".")]
    [InlineData("Bob tells you, 'You have entered West Freeport.'")]
    [InlineData("You say, 'You have entered West Freeport.'")]
    [InlineData("You have entered West Freeport. Meet me at the bank.")]
    public void Not_a_zone(string line)
    {
        Assert.Null(_parser.Parse(Stamp + line));
    }

    [Fact]
    public void Zones_are_left_out_of_uploads_when_sharing_is_off()
    {
        var body = new UploadBody
        {
            Logger = "Hogfather",
            Events =
            [
                new CombatEvent { Time = 1, Kind = EventKind.Zone, Actor = "Hogfather", Other = "Vex Thal" },
                new CombatEvent { Time = 2, Kind = EventKind.Died, Target = "a gnoll" },
            ]
        };

        Assert.Same(body, Uploader.WithoutZonesUnless(true, body));
        Assert.Equal([EventKind.Died], Uploader.WithoutZonesUnless(false, body).Events.Select(e => e.Kind));
        Assert.True(new Settings().ShareZone);
    }

    [Fact]
    public void Start_up_finds_the_last_zone_entered_and_the_last_line()
    {
        Directory.CreateDirectory(_folder);
        var path = Path.Combine(_folder, "eqlog_Hogfather_pq.proj.txt");
        var lines = new List<string>
        {
            "[Tue Oct 01 10:00:00 2024] You have entered West Freeport.",
            "[Tue Oct 01 10:05:00 2024] You have entered Vex Thal.",
        };
        // Plenty after it, so the zone line is several chunks back from the end and lines straddle chunks.
        for (var i = 0; i < 20_000; i++)
        {
            lines.Add($"[Tue Oct 01 10:10:00 2024] a gnoll hits Bob for {i} points of damage.");
        }
        lines.Add("[Tue Oct 01 10:25:22 2024] an armadillo died.");
        File.WriteAllText(path, string.Join("\r\n", lines) + "\r\n");
        var log = LogFile.Find(path);
        var length = new FileInfo(path).Length;

        var (zone, since, lastLine) = LogWatcher.LookBack(log, _parser, length, 64L * 1024 * 1024);
        Assert.Equal(("Vex Thal", StampTime - 20 * 60 - 22, StampTime), (zone, since, lastLine));

        // Not that far back: no zone, but the last line's time is still known.
        Assert.Equal((null, 0L, StampTime), LogWatcher.LookBack(log, _parser, length, 1024));
    }
}
