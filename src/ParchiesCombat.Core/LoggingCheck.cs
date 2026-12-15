namespace ParchiesCombat;

/// <summary>
/// Is EverQuest's logging off? With the game running, a log that isn't being written means nothing is sent, and
/// the app would otherwise look perfectly happy: an old log is still there to follow.
/// </summary>
public static class LoggingCheck
{
    /// <summary>How long the game gets to write its first line before it's doubted.</summary>
    public static readonly TimeSpan Starting = TimeSpan.FromSeconds(90);

    /// <summary>EverQuest writes something every few minutes even when nothing much is happening.</summary>
    public static readonly TimeSpan Quiet = TimeSpan.FromMinutes(10);

    /// <param name="gameStartedUtc">When EverQuest started, if Windows will say.</param>
    /// <param name="lastWrittenUtc">The latest any followed log was written or grew; null if there are no logs.</param>
    /// <param name="watchingSinceUtc">When the app first saw the game running.</param>
    public static bool LooksOff(DateTime? gameStartedUtc, DateTime? lastWrittenUtc, DateTime watchingSinceUtc, DateTime nowUtc)
    {
        if (nowUtc - (gameStartedUtc ?? watchingSinceUtc) < Starting)
        {
            return false;
        }
        if (lastWrittenUtc is not { } written)
        {
            return true;
        }
        // Nothing since the game started, or nothing for a long while (turned off part way through).
        return written < gameStartedUtc || nowUtc - written > Quiet;
    }
}
