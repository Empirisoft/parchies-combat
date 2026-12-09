using System.Globalization;
using System.Text.RegularExpressions;

namespace ParchiesCombat;

/// <summary>
/// Reads EverQuest log lines and keeps only combat. Each line is checked against a short, fixed list of combat
/// patterns (below); anything that doesn't match one exactly is dropped and never looked at again. Chat (says,
/// tells, guild, shouts, channels) can't match: every chat line has a quote mark in it, and any line with a quote
/// mark is dropped before the patterns are tried. The two exceptions are a pet saying "My leader is ..." and
/// "You have entered (zone).", each matched whole, so no other words can come through with them.
/// </summary>
public sealed partial class LogParser
{
    /// <summary>The character whose log this is: "You" in a line becomes this name.</summary>
    public string Logger { get; }

    /// <summary>The time zone the log's times are in (the PC's own, unless told otherwise).</summary>
    readonly TimeZoneInfo _zone;

    public LogParser(string logger, TimeZoneInfo? zone = null)
    {
        Logger = logger;
        _zone = zone ?? TimeZoneInfo.Local;
    }

    // ---------- The patterns: these are the only lines ever used ----------

    // "[Tue Oct 01 10:25:22 2024] text"
    [GeneratedRegex(@"^\[(?<when>[A-Z][a-z]{2} [A-Z][a-z]{2} [ \d]\d \d\d:\d\d:\d\d \d{4})\] (?<text>.+)$")]
    private static partial Regex Stamped();

    // Melee by anyone you can see. The verbs are listed so a name with spaces ("Froglok dar knight") splits right.
    const string ThirdPersonVerbs = "hits|slashes|crushes|pierces|punches|kicks|bashes|backstabs|bites|claws|gores|mauls|stings|smashes|slams|strikes|rends|slices|shoots|frenzies on";
    const string FirstPersonVerbs = "hit|slash|crush|pierce|punch|kick|bash|backstab|bite|claw|gore|maul|sting|smash|slam|strike|rend|slice|shoot|frenzy on";

    // "Froglok dar knight slashes a gnoll for 25 points of damage."  "A gnoll hits YOU for 7 points of damage."
    [GeneratedRegex(@"^(?<a>.+?) (?<v>" + ThirdPersonVerbs + @") (?<d>.+?) for (?<n>\d+) points? of damage\.$")]
    private static partial Regex Melee();

    // "You crush a froglok for 2 points of damage."
    [GeneratedRegex(@"^You (?<v>" + FirstPersonVerbs + @") (?<d>.+?) for (?<n>\d+) points? of damage\.$")]
    private static partial Regex MyMelee();

    // "a fierce lookout was hit by non-melee for 370 points of damage."
    [GeneratedRegex(@"^(?<d>.+?) was hit by non-melee for (?<n>\d+) points? of damage\.$")]
    private static partial Regex NonMelee();

    // "Eern hit Hendin Shadow Master for 1750 points of non-melee damage." Spells, procs and damage shields, with
    // whose they were: the game names the caster to everyone but the caster (whose own log says "was hit by").
    [GeneratedRegex(@"^(?<a>.+?) hit (?<d>.+?) for (?<n>\d+) points? of non-melee damage\.$")]
    private static partial Regex NamedNonMelee();

    // "You were hit by non-melee for 12 damage."
    [GeneratedRegex(@"^You were hit by non-melee for (?<n>\d+) damage\.$")]
    private static partial Regex NonMeleeOnMe();

    // "a giant scarab has taken 24 damage from your Suffocating Sphere."
    [GeneratedRegex(@"^(?<d>.+?) has taken (?<n>\d+) damage from your (?<s>.+?)\.$")]
    private static partial Regex MyDot();

    // "a gnoll has been slain by Bob!"
    [GeneratedRegex(@"^(?<d>.+?) has been slain by (?<a>.+?)!$")]
    private static partial Regex Slain();

    // "You have slain a gnoll!"
    [GeneratedRegex(@"^You have slain (?<d>.+?)!$")]
    private static partial Regex ISlew();

    // "You have been slain by a gnoll!"
    [GeneratedRegex(@"^You have been slain by (?<a>.+?)!$")]
    private static partial Regex SlainMe();

    // "an armadillo died."  "You died."
    [GeneratedRegex(@"^(?<d>.+?) died\.$")]
    private static partial Regex Died();

    // "You begin casting Choke."
    [GeneratedRegex(@"^You begin casting (?<s>.+?)\.$")]
    private static partial Regex Cast();

    // "Your target resisted the Choke spell."
    [GeneratedRegex(@"^Your target resisted the (?<s>.+?) spell\.$")]
    private static partial Regex Resisted();

    // "You have entered West Freeport."  "You have entered Nagafen's Lair."  Matched whole, before quote marks are
    // looked at (zone names can have an apostrophe), and only letters, digits, spaces and ' , ` - ( ) can be in the
    // name, so no other words can come through with it.
    [GeneratedRegex(@"^You have entered (?<o>[A-Za-z][A-Za-z0-9 ',`()\-]{0,63})\.$")]
    private static partial Regex Zone();

    // Messages that look like zoning but aren't: "You have entered an area where levitation effects do not
    // function." and "You have entered an Arena (PvP) area."
    [GeneratedRegex(@"^an (?:area|Arena)\b")]
    private static partial Regex NotAZone();

    // "Konab says 'My leader is Kayly.'" (the one line with a quote mark that is used, matched whole)
    [GeneratedRegex(@"^(?<a>[A-Za-z`]+) says,? 'My leader is (?<o>[A-Za-z`]+)\.'$")]
    private static partial Regex PetLeader();

    /// <summary>
    /// The combat event in this log line, or null if it isn't one of the combat lines above. Null is the answer
    /// for almost every line that isn't a fight.
    /// </summary>
    public CombatEvent? Parse(string line)
    {
        var stamped = Stamped().Match(line);
        if (!stamped.Success)
        {
            return null;
        }
        var text = stamped.Groups["text"].Value.TrimEnd();
        var time = ToUnixTime(stamped.Groups["when"].Value);
        if (time == null)
        {
            return null;
        }

        var pet = PetLeader().Match(text);
        if (pet.Success)
        {
            return Event(time.Value, EventKind.Pet, actor: pet.Groups["a"].Value, other: pet.Groups["o"].Value);
        }

        var zone = Zone().Match(text);
        if (zone.Success)
        {
            return NotAZone().IsMatch(zone.Groups["o"].Value) ? null : Event(time.Value, EventKind.Zone, actor: Logger, other: zone.Groups["o"].Value);
        }

        // Anything with a quote mark in it is chat (or an emote quoting someone): never used.
        if (text.Contains('\'') || text.Contains('"'))
        {
            return null;
        }

        Match m;
        if ((m = MyMelee().Match(text)).Success)
        {
            return Event(time.Value, EventKind.Melee, actor: Logger, verb: ThirdPerson(m.Groups["v"].Value), target: Me(m.Groups["d"].Value), amount: m.Groups["n"].Value);
        }
        if ((m = NonMeleeOnMe().Match(text)).Success)
        {
            return Event(time.Value, EventKind.NonMelee, target: Logger, amount: m.Groups["n"].Value);
        }
        if ((m = NamedNonMelee().Match(text)).Success)
        {
            return Event(time.Value, EventKind.NonMelee, actor: Me(m.Groups["a"].Value), target: Me(m.Groups["d"].Value), amount: m.Groups["n"].Value);
        }
        if ((m = NonMelee().Match(text)).Success)
        {
            return Event(time.Value, EventKind.NonMelee, target: Me(m.Groups["d"].Value), amount: m.Groups["n"].Value);
        }
        if ((m = Melee().Match(text)).Success && !text.StartsWith("You ", StringComparison.Ordinal))
        {
            return Event(time.Value, EventKind.Melee, actor: m.Groups["a"].Value, verb: m.Groups["v"].Value, target: Me(m.Groups["d"].Value), amount: m.Groups["n"].Value);
        }
        if ((m = MyDot().Match(text)).Success)
        {
            return Event(time.Value, EventKind.Dot, actor: Logger, target: Me(m.Groups["d"].Value), amount: m.Groups["n"].Value, spell: m.Groups["s"].Value);
        }
        if ((m = SlainMe().Match(text)).Success)
        {
            return Event(time.Value, EventKind.Slain, actor: m.Groups["a"].Value, target: Logger);
        }
        if ((m = ISlew().Match(text)).Success)
        {
            return Event(time.Value, EventKind.Slain, actor: Logger, target: m.Groups["d"].Value);
        }
        if ((m = Slain().Match(text)).Success)
        {
            return Event(time.Value, EventKind.Slain, actor: Me(m.Groups["a"].Value), target: m.Groups["d"].Value);
        }
        if (text == "You died.")
        {
            return Event(time.Value, EventKind.Died, target: Logger);
        }
        if ((m = Died().Match(text)).Success)
        {
            return Event(time.Value, EventKind.Died, target: m.Groups["d"].Value);
        }
        if ((m = Cast().Match(text)).Success)
        {
            return Event(time.Value, EventKind.Cast, actor: Logger, spell: m.Groups["s"].Value);
        }
        if (text == "Your spell is interrupted.")
        {
            return Event(time.Value, EventKind.Interrupted, actor: Logger);
        }
        if (text == "Your spell fizzles!")
        {
            return Event(time.Value, EventKind.Fizzle, actor: Logger);
        }
        if ((m = Resisted().Match(text)).Success)
        {
            return Event(time.Value, EventKind.Resist, actor: Logger, spell: m.Groups["s"].Value);
        }
        return null;
    }

    /// <summary>"YOU" (a hit on you) and "you" (slain by you) are the logger.</summary>
    string Me(string name) => name is "YOU" or "you" or "You" ? Logger : name;

    /// <summary>"slash" → "slashes", so your own hits read like everyone else's.</summary>
    static string ThirdPerson(string verb) => verb switch
    {
        "frenzy on" => "frenzies on",
        _ when verb.EndsWith("sh", StringComparison.Ordinal) || verb.EndsWith("ch", StringComparison.Ordinal) => verb + "es",
        _ => verb + "s"
    };

    /// <summary>Names longer than this aren't EverQuest names: such a line is dropped.</summary>
    public const int MaxNameLength = 64;

    static CombatEvent? Event(long time, string kind, string? actor = null, string? target = null, string? amount = null,
        string? verb = null, string? spell = null, string? other = null)
    {
        int? n = null;
        if (amount != null)
        {
            if (!int.TryParse(amount, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
            {
                return null;
            }
            n = value;
        }
        if (TooLong(actor) || TooLong(target) || TooLong(spell) || TooLong(other))
        {
            return null;
        }
        return new CombatEvent { Time = time, Kind = kind, Actor = actor, Target = target, Amount = n, Verb = verb, Spell = spell, Other = other };
    }

    static bool TooLong(string? value) => value != null && (value.Length > MaxNameLength || value.Any(char.IsControl));

    /// <summary>The log's local time as Unix seconds UTC, or null if it isn't a real date and time.</summary>
    internal long? ToUnixTime(string when)
    {
        // The day of the month is padded with a space in some clients ("Dec  9").
        var normal = when.Replace("  ", " ", StringComparison.Ordinal);
        if (!DateTime.TryParseExact(normal, ["ddd MMM dd HH:mm:ss yyyy", "ddd MMM d HH:mm:ss yyyy"], CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var local))
        {
            return null;
        }
        try
        {
            var utc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), _zone);
            return new DateTimeOffset(utc, TimeSpan.Zero).ToUnixTimeSeconds();
        }
        catch (ArgumentException)
        {
            // A time that doesn't exist (the hour skipped when daylight saving starts).
            return null;
        }
    }

    /// <summary>The time of any stamped line (combat or not), as Unix seconds UTC: how far the log has got.</summary>
    public long? TimeOf(string line)
    {
        var stamped = Stamped().Match(line);
        return stamped.Success ? ToUnixTime(stamped.Groups["when"].Value) : null;
    }
}
