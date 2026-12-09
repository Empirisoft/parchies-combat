using System.Text.Json.Serialization;

namespace ParchiesCombat;

/// <summary>
/// One fact taken from a combat line of the log. This is everything that leaves your PC: see PROTOCOL.md for what
/// each kind means and the exact log lines it comes from. Short property names keep uploads small.
/// </summary>
public sealed record CombatEvent
{
    /// <summary>When it happened: Unix time in seconds, UTC.</summary>
    [JsonPropertyName("t")]
    public long Time { get; init; }

    /// <summary>The kind of event: one of <see cref="EventKind"/>'s values.</summary>
    [JsonPropertyName("k")]
    public string Kind { get; init; } = "";

    /// <summary>Who did it (the attacker, the killer, the pet), if the line says.</summary>
    [JsonPropertyName("a")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Actor { get; init; }

    /// <summary>Who it was done to (the target, the one who died).</summary>
    [JsonPropertyName("d")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Target { get; init; }

    /// <summary>The amount of damage.</summary>
    [JsonPropertyName("n")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Amount { get; init; }

    /// <summary>The melee verb as the log has it: "slashes", "kicks", "backstabs".</summary>
    [JsonPropertyName("v")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Verb { get; init; }

    /// <summary>A spell's name (your own casts, your DoTs, your resisted spells).</summary>
    [JsonPropertyName("s")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Spell { get; init; }

    /// <summary>A zone's name, or a pet's owner.</summary>
    [JsonPropertyName("o")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Other { get; init; }
}

/// <summary>The kinds of event. Nothing else is ever sent.</summary>
public static class EventKind
{
    /// <summary>A melee hit (or a pet's), by anyone you could see: a, v, d, n.</summary>
    public const string Melee = "melee";

    /// <summary>Spell, proc or damage shield damage. The game doesn't say whose: d, n.</summary>
    public const string NonMelee = "nonmelee";

    /// <summary>A tick of one of your own damage-over-time spells: a (you), d, n, s.</summary>
    public const string Dot = "dot";

    /// <summary>A death with its killer: a, d.</summary>
    public const string Slain = "slain";

    /// <summary>A death with no killer named: d.</summary>
    public const string Died = "died";

    /// <summary>You began casting a spell: a (you), s.</summary>
    public const string Cast = "cast";

    /// <summary>Your spell was interrupted: a (you).</summary>
    public const string Interrupted = "interrupted";

    /// <summary>Your spell fizzled: a (you).</summary>
    public const string Fizzle = "fizzle";

    /// <summary>Your target resisted your spell: a (you), s.</summary>
    public const string Resist = "resist";

    /// <summary>You entered a zone: a (you), o (the zone).</summary>
    public const string Zone = "zone";

    /// <summary>A pet named its owner ("My leader is ..."): a (the pet), o (the owner).</summary>
    public const string Pet = "pet";

    public static readonly IReadOnlyList<string> All = [Melee, NonMelee, Dot, Slain, Died, Cast, Interrupted, Fizzle, Resist, Zone, Pet];
}

/// <summary>
/// The body of one upload (POST /api/combat/uploads). It says which character's log it is from and which span of
/// time it covers: an upload replaces anything that character's log sent before for the same span, so sending the
/// same raid twice never counts it twice.
/// </summary>
public sealed record UploadBody
{
    [JsonPropertyName("format")]
    public int Format { get; init; } = 1;

    /// <summary>The client's name and version, e.g. "parchies-combat/0.1.0".</summary>
    [JsonPropertyName("client")]
    public string Client { get; init; } = "";

    /// <summary>The character whose log this is (from the file name, eqlog_Name_server.txt).</summary>
    [JsonPropertyName("logger")]
    public string Logger { get; init; } = "";

    /// <summary>The server part of the log's file name, e.g. "pq.proj".</summary>
    [JsonPropertyName("server")]
    public string Server { get; init; } = "";

    /// <summary>The span covered, Unix seconds UTC: from is included, to is not.</summary>
    [JsonPropertyName("from")]
    public long From { get; init; }

    [JsonPropertyName("to")]
    public long To { get; init; }

    [JsonPropertyName("events")]
    public IReadOnlyList<CombatEvent> Events { get; init; } = [];
}
