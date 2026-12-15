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

        // Hit points and target, which are sent by the game's own fast loop (see FastAsync), not the 2-second poll.
        public readonly object FastLock = new();
        public Dictionary<string, int> Hp = [];
        public string? HpCharacter;
        public DateTime HpAtUtc;
        public PlayerTarget? Target;
        public string? TargetCharacter;
        public DateTime TargetChangedUtc;
        public volatile bool Gone;
    }

    /// <summary>Hit points are sent the moment they change, and all of them this often so the site knows we're still looking.</summary>
    static readonly TimeSpan HpHeartbeat = TimeSpan.FromSeconds(3);

    /// <summary>A target is sent once it has held this long (tabbing through mobs isn't), and again this often while kept.</summary>
    static readonly TimeSpan TargetSettle = TimeSpan.FromMilliseconds(400);
    static readonly TimeSpan TargetRepeat = TimeSpan.FromSeconds(8);

    readonly Dictionary<int, Game> _games = [];
    readonly HashSet<int> _noZeal = [];
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _refused = new(StringComparer.OrdinalIgnoreCase);
    readonly CancellationTokenSource _stop = new();
    readonly Func<IEnumerable<int>> _running = games ?? RunningGames;
    string? _lastAnswer;
    bool _siteCannot;
    bool _siteCannotHp;
    bool _siteCannotTarget;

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
            if (game.Raid is not { } raid || now - raid.AtUtc > Current || _refused.ContainsKey(raid.Character))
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
            _refused[raid.Character] = true;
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
            game.Gone = true;
            _games.Remove(id);
        }
        foreach (var id in running.Where(id => !_games.ContainsKey(id)))
        {
            var game = new Game();
            _games[id] = game;
            game.Reading = ReadAsync(id, game);
            _ = FastAsync(game);
        }
    }

    async Task ReadAsync(int id, Game game)
    {
        try
        {
            await ZealPipe.ReadAsync(id, () => game.Connected = true,
                (character, members) =>
                {
                    game.Raid = new Seen(character, members, DateTime.UtcNow);
                    var hp = members.Where(m => m.Hp != null).ToDictionary(m => m.Name, m => m.Hp!.Value, StringComparer.OrdinalIgnoreCase);
                    lock (game.FastLock)
                    {
                        (game.Hp, game.HpCharacter, game.HpAtUtc) = (hp, character, DateTime.UtcNow);
                    }
                },
                _stop.Token,
                (character, target) =>
                {
                    lock (game.FastLock)
                    {
                        game.TargetCharacter = character;
                        if (target != game.Target)
                        {
                            (game.Target, game.TargetChangedUtc) = (target, DateTime.UtcNow);
                        }
                    }
                });
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException)
        {
            // Tried again at the next poll.
        }
    }

    /// <summary>
    /// The priority lane, looking about ten times a second: any raider's hit points that changed go to the site at once
    /// (and all of them every few seconds), then the target. One request at a time, so it never piles up behind a
    /// slow site; the newest values are what is sent.
    /// </summary>
    async Task FastAsync(Game game)
    {
        var sentHp = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var lastHpSend = DateTime.MinValue;
        PlayerTarget? sentTarget = null;
        var targetSent = false;
        var lastTargetSend = DateTime.MinValue;
        var retryAt = DateTime.MinValue;
        try
        {
            while (!game.Gone && !_stop.IsCancellationRequested)
            {
                await Task.Delay(100, _stop.Token);
                var now = DateTime.UtcNow;
                Dictionary<string, int> hp;
                string? hpCharacter, targetCharacter;
                DateTime hpAt, targetChanged;
                PlayerTarget? target;
                lock (game.FastLock)
                {
                    (hp, hpCharacter, hpAt) = (game.Hp, game.HpCharacter, game.HpAtUtc);
                    (target, targetCharacter, targetChanged) = (game.Target, game.TargetCharacter, game.TargetChangedUtc);
                }

                if (!_siteCannotHp && hpCharacter != null && !_refused.ContainsKey(hpCharacter) && now - hpAt <= Current && hp.Count > 0)
                {
                    var changed = hp.Where(h => !sentHp.TryGetValue(h.Key, out var old) || old != h.Value).ToList();
                    var beat = now - lastHpSend >= HpHeartbeat;
                    if (changed.Count > 0 || beat)
                    {
                        var send = (beat ? hp : changed.ToDictionary(c => c.Key, c => c.Value)).Select(h => new Uploader.HpSeen(h.Key, h.Value)).ToList();
                        lastHpSend = now;
                        foreach (var h in hp)
                        {
                            sentHp[h.Key] = h.Value;
                        }
                        try
                        {
                            await uploader.SendHpAsync(hpCharacter, send, _stop.Token);
                        }
                        catch (UserError ex) when (ex.StatusCode == 404)
                        {
                            _siteCannotHp = true;
                        }
                        catch (UserError)
                        {
                            // Sent again at the next change or heartbeat.
                        }
                    }
                }

                if (!_siteCannotTarget && targetCharacter != null && !_refused.ContainsKey(targetCharacter))
                {
                    var settled = now - targetChanged >= TargetSettle;
                    var due = target != sentTarget || !targetSent ? settled : target != null && now - lastTargetSend >= TargetRepeat;
                    // Nothing to say before there has ever been a target: only a clear after one.
                    if (due && now >= retryAt && !(target == null && !targetSent))
                    {
                        (sentTarget, targetSent, lastTargetSend) = (target, target != null, now);
                        try
                        {
                            await uploader.SendTargetAsync(targetCharacter, target, _stop.Token);
                        }
                        catch (UserError ex) when (ex.StatusCode == 404)
                        {
                            _siteCannotTarget = true;
                        }
                        catch (UserError)
                        {
                            (targetSent, retryAt) = (false, now.AddSeconds(5));
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }
}
