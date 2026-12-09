using ParchiesCombat;

namespace ParchiesCombat.Tests;

public class LogParserTests
{
    // Times are read in UTC here, so the expected Unix times don't depend on the PC running the tests.
    readonly LogParser _parser = new("Hogfather", TimeZoneInfo.Utc);

    const string Stamp = "[Tue Oct 01 10:25:22 2024] ";
    const long StampTime = 1727778322;

    CombatEvent? Parse(string text) => _parser.Parse(Stamp + text);

    [Fact]
    public void Time_is_read_as_unix_seconds()
    {
        Assert.Equal(StampTime, Parse("an armadillo died.")!.Time);
    }

    [Fact]
    public void Local_time_is_converted_to_utc()
    {
        // A fixed UTC+10 zone (the tests run without ICU, so zones can't be looked up by IANA name on Windows).
        var plusTen = TimeZoneInfo.CreateCustomTimeZone("Test+10", TimeSpan.FromHours(10), "UTC+10", "UTC+10");
        var parser = new LogParser("Hogfather", plusTen);
        // 10:25:22 at UTC+10 is 00:25:22 UTC.
        Assert.Equal(StampTime - 10 * 3600, parser.Parse(Stamp + "an armadillo died.")!.Time);
    }

    [Theory]
    [InlineData("Froglok dar knight slashes a gnoll for 25 points of damage.", "Froglok dar knight", "slashes", "a gnoll", 25)]
    [InlineData("Xtik slices froglok dar knight for 31 points of damage.", "Xtik", "slices", "froglok dar knight", 31)]
    [InlineData("Bob backstabs The Ghost of Kindle for 1 point of damage.", "Bob", "backstabs", "The Ghost of Kindle", 1)]
    [InlineData("A Chokidai Whelp bites YOU for 7 points of damage.", "A Chokidai Whelp", "bites", "Hogfather", 7)]
    [InlineData("A Di`zok Partisan hits Bob for 80 points of damage.", "A Di`zok Partisan", "hits", "Bob", 80)]
    [InlineData("Bob frenzies on a gnoll for 40 points of damage.", "Bob", "frenzies on", "a gnoll", 40)]
    public void Melee_by_anyone(string text, string actor, string verb, string target, int amount)
    {
        var e = Parse(text)!;
        Assert.Equal((EventKind.Melee, actor, verb, target, (int?)amount), (e.Kind, e.Actor, e.Verb, e.Target, e.Amount));
    }

    [Theory]
    [InlineData("You crush froglok jin shaman for 2 points of damage.", "crushes")]
    [InlineData("You slash a gnoll for 2 points of damage.", "slashes")]
    [InlineData("You punch a gnoll for 2 points of damage.", "punches")]
    [InlineData("You kick a gnoll for 2 points of damage.", "kicks")]
    [InlineData("You frenzy on a gnoll for 2 points of damage.", "frenzies on")]
    public void My_melee_is_mine_and_reads_like_everyone_elses(string text, string verb)
    {
        var e = Parse(text)!;
        Assert.Equal((EventKind.Melee, "Hogfather", verb), (e.Kind, e.Actor, e.Verb));
    }

    [Fact]
    public void Non_melee_has_no_attacker()
    {
        var e = Parse("a fierce lookout was hit by non-melee for 370 points of damage.")!;
        Assert.Equal((EventKind.NonMelee, null, "a fierce lookout", (int?)370), (e.Kind, e.Actor, e.Target, e.Amount));

        var me = Parse("You were hit by non-melee for 12 damage.")!;
        Assert.Equal((EventKind.NonMelee, "Hogfather", (int?)12), (me.Kind, me.Target, me.Amount));
    }

    [Fact]
    public void Non_melee_by_someone_else_names_them()
    {
        var e = Parse("Eern hit Hendin Shadow Master for 1750 points of non-melee damage.")!;
        Assert.Equal((EventKind.NonMelee, "Eern", "Hendin Shadow Master", (int?)1750), (e.Kind, e.Actor, e.Target, e.Amount));

        var pet = Parse("Frats`s warder hit a hill giant for 23 points of non-melee damage.")!;
        Assert.Equal(("Frats`s warder", "a hill giant"), (pet.Actor, pet.Target));

        var onMe = Parse("Lord Feshlak hit YOU for 300 points of non-melee damage.")!;
        Assert.Equal(("Lord Feshlak", "Hogfather"), (onMe.Actor, onMe.Target));

        Assert.Null(Parse("Eern hit Hendin Shadow Master for 1750 points of non-melee damage. Honest."));
    }

    [Fact]
    public void My_dot()
    {
        var e = Parse("The Lord of Injustice has taken 61 damage from your Gasping Embrace.")!;
        Assert.Equal((EventKind.Dot, "Hogfather", "The Lord of Injustice", (int?)61, "Gasping Embrace"), (e.Kind, e.Actor, e.Target, e.Amount, e.Spell));
    }

    [Theory]
    [InlineData("a gnoll has been slain by Bob!", EventKind.Slain, "Bob", "a gnoll")]
    [InlineData("You have slain a decaying skeleton!", EventKind.Slain, "Hogfather", "a decaying skeleton")]
    [InlineData("You have been slain by an orc warrior!", EventKind.Slain, "an orc warrior", "Hogfather")]
    [InlineData("an armadillo died.", EventKind.Died, null, "an armadillo")]
    [InlineData("You died.", EventKind.Died, null, "Hogfather")]
    public void Deaths(string text, string kind, string? actor, string target)
    {
        var e = Parse(text)!;
        Assert.Equal((kind, actor, target), (e.Kind, e.Actor, e.Target));
    }

    [Theory]
    [InlineData("You begin casting Choke.", EventKind.Cast, "Choke")]
    [InlineData("Your spell is interrupted.", EventKind.Interrupted, null)]
    [InlineData("Your spell fizzles!", EventKind.Fizzle, null)]
    [InlineData("Your target resisted the Mesmerize spell.", EventKind.Resist, "Mesmerize")]
    public void My_casting(string text, string kind, string? spell)
    {
        var e = Parse(text)!;
        Assert.Equal((kind, "Hogfather", spell), (e.Kind, e.Actor, e.Spell));
    }

    [Fact]
    public void Zone_and_pet_owner()
    {
        var zone = Parse("You have entered West Freeport.")!;
        Assert.Equal((EventKind.Zone, "West Freeport"), (zone.Kind, zone.Other));

        var pet = Parse("Konab says 'My leader is Kayly.'")!;
        Assert.Equal((EventKind.Pet, "Konab", "Kayly"), (pet.Kind, pet.Actor, pet.Other));
    }

    /// <summary>The privacy promise: chat and everything else that isn't combat is never used.</summary>
    [Theory]
    [InlineData("Rotwind shouts, 'Faydedar hits YOU for 273 points of damage.'")]
    [InlineData("Bob tells you, 'meet me at the bank'")]
    [InlineData("You told Bob, 'on my way'")]
    [InlineData("Bob tells the guild, 'Bob slashes a gnoll for 25 points of damage.'")]
    [InlineData("Bob says, 'My leader is Kayly. Also here is a secret.'")]
    [InlineData("Bob tells General:1, 'a gnoll was hit by non-melee for 5 points of damage.'")]
    [InlineData("Bob auctions, 'WTS a gnoll has been slain by Bob!'")]
    [InlineData("You have been healed for 84 points of damage.")]
    [InlineData("You feel your life force draining into your mind.  You have taken 5 points of damage.")]
    [InlineData("Your Mesmerize spell has worn off.")]
    [InlineData("Bigpunisher Scores a critical hit!(39)")]
    [InlineData("A forsaken blademaster is surrounded by flickering flames.")]
    [InlineData("You have finished memorizing Group Resist Magic.")]
    [InlineData("Guild MOTD: raid tonight")]
    public void Everything_else_is_left_out(string text)
    {
        Assert.Null(Parse(text));
    }

    [Theory]
    [InlineData("Froglok dar knight slashes a gnoll for 25 points of damage.")] // no time stamp
    [InlineData("[Tue Feb 30 10:25:22 2024] an armadillo died.")] // not a real date
    public void Unstamped_or_bad_lines_are_left_out(string line)
    {
        Assert.Null(_parser.Parse(line));
    }

    [Fact]
    public void Absurdly_long_names_are_left_out()
    {
        Assert.Null(Parse(new string('x', 100) + " hits a gnoll for 5 points of damage."));
    }
}
