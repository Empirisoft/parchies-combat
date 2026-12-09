namespace ParchiesCombat;

/// <summary>An event in plain words, for showing people what is sent.</summary>
public static class EventText
{
    public static string Describe(CombatEvent e) => e.Kind switch
    {
        EventKind.Melee => $"{e.Actor} {e.Verb} {e.Target} for {e.Amount}",
        EventKind.NonMelee => e.Actor == null ? $"{e.Target} was hit by non-melee for {e.Amount}" : $"{e.Actor} hit {e.Target} for {e.Amount} (non-melee)",
        EventKind.Dot => $"{e.Target} took {e.Amount} from {e.Actor}'s {e.Spell}",
        EventKind.Slain => $"{e.Target} was slain by {e.Actor}",
        EventKind.Died => $"{e.Target} died",
        EventKind.Cast => $"{e.Actor} began casting {e.Spell}",
        EventKind.Interrupted => $"{e.Actor}'s spell was interrupted",
        EventKind.Fizzle => $"{e.Actor}'s spell fizzled",
        EventKind.Resist => $"{e.Actor}'s {e.Spell} was resisted",
        EventKind.Zone => $"{e.Actor} entered {e.Other}",
        EventKind.Pet => $"{e.Actor} is {e.Other}'s pet",
        _ => e.Kind
    };

    /// <summary>"21:04:12  Bob slashes a gnoll for 25", in the PC's own time.</summary>
    public static string Line(CombatEvent e) =>
        $"{DateTimeOffset.FromUnixTimeSeconds(e.Time).ToLocalTime():yyyy-MM-dd HH:mm:ss}  {Describe(e)}";
}
