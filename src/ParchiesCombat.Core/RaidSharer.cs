using System.Diagnostics;

namespace ParchiesCombat;

/// <summary>
/// Sends the raid you're in to Parchies, from Zeal: when someone joins, leaves or changes group, and every minute while you're in
/// it. The site keeps tonight's roster by it and takes the raid ticks. Without Zeal, or outside a raid, nothing is
/// sent.
/// </summary>
public sealed class RaidSharer(Uploader uploader, Action<string> report, Func<IEnumerable<int>>? games = null) : IDisposable
{
    /// <summary>The raid is sent this often while nothing changes.</summary>
    static readonly TimeSpan Repeat = TimeSpan.FromSeconds(60);

    /// <summary>A change is sent once the list has held still this long: invites arrive one by one.</summary>
    public TimeSpan Settle { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Zeal gives the raid many times a second: a list older than this means no longer in a raid.</summary>
    static readonly TimeSpan Current = TimeSpan.FromSeconds(10);

    sealed record Seen(string Character, List<RaidMember> Members, DateTime AtUtc);

    /// <summary>One running game.</summary>
    sealed class Game
    {
        public volatile Seen? Raid;
        public Task Reading = Task.CompletedTask;
        public bool Connected;
        public string? Changed;
        public DateTime ChangedAt;
        public string? Sent;
        public DateTime SentAt;
    }

    readonly Dictionary<int, Game> _games = [];
    readonly HashSet<int> _noZeal = [];
    readonly HashSet<string> _refused = new(StringComparer.OrdinalIgnoreCase);
    readonly CancellationTokenSource _stop = new();
    readonly Func<IEnumerable<int>> _running = games ?? RunningGames;
    string? _lastAnswer;
    bool _siteCannot;

    static IEnumerable<int> RunningGames()
    {
        foreach (var process in Process.GetProcessesByName("eqgame"))
        {
            using (process)
            {
                yield return process.Id;
            }
        }
    }

    /// <summary>Called every couple of seconds while sending: follows the running games and sends what's due.</summary>
    public async Task PollAsync()
    {
        if (_siteCannot)
        {
            return;
        }
        Follow();
        var now = DateTime.UtcNow;
        foreach (var game in _games.Values)
        {
            if (game.Raid is not { } raid || now - raid.AtUtc > Current || _refused.Contains(raid.Character))
            {
                continue;
            }
            var list = raid.Character + ":" + string.Join(",", raid.Members.Select(m => $"{m.Name}/{m.Group}/{m.Rank}").Order(StringComparer.OrdinalIgnoreCase));
            if (list != game.Changed)
            {
                (game.Changed, game.ChangedAt) = (list, now);
            }
            var due = list != game.Sent ? now - game.ChangedAt >= Settle : now - game.SentAt >= Repeat;
            if (!due)
            {
                continue;
            }
            // Counted as sent even if it fails, so a site that's down is asked again in a minute, not at once.
            (game.Sent, game.SentAt) = (list, now);
            await SendAsync(raid);
        }
    }

    async Task SendAsync(Seen raid)
    {
        try
        {
            var answer = await uploader.SendRaidAsync(raid.Character, raid.Members);
            // Said once, and again only if it changes.
            var said = answer.Recording ? $"Sending your raid list: {answer.Message}" : answer.Message;
            if (said != _lastAnswer)
            {
                report(said);
                _lastAnswer = said;
            }
        }
        catch (UserError ex) when (ex.StatusCode == 404)
        {
            _siteCannot = true;
            report("This Parchies doesn't take raid lists yet.");
        }
        catch (UserError ex) when (ex.StatusCode == 403)
        {
            _refused.Add(raid.Character);
            report($"Not sending {raid.Character}'s raid list: {ex.Message}");
        }
        catch (UserError ex) when (ex.StatusCode != 401)
        {
            report($"Raid list not sent ({ex.Message}). Will try again.");
        }
    }

    /// <summary>Starts reading each game's Zeal pipe, and forgets games that have closed.</summary>
    void Follow()
    {
        var running = _running().ToHashSet();
        foreach (var (id, game) in _games.Where(g => g.Value.Reading.IsCompleted || !running.Contains(g.Key)).ToList())
        {
            // A game without Zeal, or one that won't be read: said once, and tried again quietly.
            if (!game.Connected && running.Contains(id) && _noZeal.Add(id))
            {
                report("Couldn't connect to Zeal in a running game, so its raid list isn't sent.");
            }
            _games.Remove(id);
        }
        foreach (var id in running.Where(id => !_games.ContainsKey(id)))
        {
            var game = new Game();
            _games[id] = game;
            game.Reading = ReadAsync(id, game);
        }
    }

    async Task ReadAsync(int id, Game game)
    {
        try
        {
            await ZealPipe.ReadAsync(id, () => game.Connected = true,
                (character, members) => game.Raid = new Seen(character, members, DateTime.UtcNow), _stop.Token);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException)
        {
            // Tried again at the next poll.
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }
}
