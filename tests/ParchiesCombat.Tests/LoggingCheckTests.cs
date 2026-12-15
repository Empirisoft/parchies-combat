namespace ParchiesCombat.Tests;

public sealed class LoggingCheckTests
{
    static readonly DateTime Start = new(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc);

    static bool Off(double sinceStart, double? writtenAt) => LoggingCheck.LooksOff(Start,
        writtenAt is { } w ? Start.AddMinutes(w) : null, Start, Start.AddMinutes(sinceStart));

    [Fact]
    public void A_game_just_started_is_given_time() => Assert.False(Off(1, -600));

    [Fact]
    public void Nothing_written_since_the_game_started_is_off() => Assert.True(Off(2, -600));

    [Fact]
    public void No_log_at_all_is_off() => Assert.True(Off(2, null));

    [Fact]
    public void A_log_being_written_is_fine() => Assert.False(Off(60, 58));

    [Fact]
    public void Logging_turned_off_part_way_is_noticed() => Assert.True(Off(60, 45));
}
