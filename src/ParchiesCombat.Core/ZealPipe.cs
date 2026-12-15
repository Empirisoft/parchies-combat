using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace ParchiesCombat;

/// <summary>One member of the raid, as Zeal gives it.</summary>
public sealed record RaidMember(
    [property: System.Text.Json.Serialization.JsonPropertyName("name")] string Name,
    [property: System.Text.Json.Serialization.JsonPropertyName("level")] int Level,
    [property: System.Text.Json.Serialization.JsonPropertyName("class")] string Class,
    [property: System.Text.Json.Serialization.JsonPropertyName("group")] int? Group = null,
    [property: System.Text.Json.Serialization.JsonPropertyName("rank")] string? Rank = null,
    [property: System.Text.Json.Serialization.JsonIgnore] int? Hp = null);

/// <summary>
/// The mob you have targeted, as Zeal describes it: the game's own numbers for class and race, and the zone's id.
/// Only NPCs are ever sent on (a player or a corpse isn't).
/// </summary>
public sealed record PlayerTarget(string Name, int Level, int Class, int Race, int Zone, int SpawnId);

/// <summary>
/// Reading Zeal's pipe (\\.\pipe\zeal_&lt;game's process id&gt;). Zeal writes JSON objects one after another, chat
/// among them. Only the raid list (names, groups, hit points) and, from your own player message, the target's name,
/// level, class, race and zone number are ever decoded: everything else is dropped as soon as its end is found.
/// </summary>
public static class ZealPipe
{
    /// <summary>A message is an object whose last field is its type; type 5 is the raid list.</summary>
    static ReadOnlySpan<byte> RaidEnding => "\"type\":5}"u8;

    /// <summary>Type 3 is the player message (yours: position, target, pet), sent many times a second.</summary>
    static ReadOnlySpan<byte> PlayerEnding => "\"type\":3}"u8;

    /// <summary>Longer than any message Zeal sends: a stream that got out of step starts again.</summary>
    const int MaxMessage = 1024 * 1024;

    /// <summary>Cuts the stream into its objects, keeping only the raid lists and player messages.</summary>
    public sealed class Splitter
    {
        readonly MemoryStream _message = new();
        int _depth;
        bool _inString;
        bool _escaped;

        public IEnumerable<byte[]> Feed(byte[] bytes, int count)
        {
            var found = new List<byte[]>();
            for (var i = 0; i < count; i++)
            {
                var b = bytes[i];
                if (_depth == 0 && b != (byte)'{')
                {
                    continue; // between messages
                }
                _message.WriteByte(b);
                if (_escaped)
                {
                    _escaped = false;
                }
                else if (_inString)
                {
                    _escaped = b == (byte)'\\';
                    _inString = b != (byte)'"';
                }
                else if (b == (byte)'"')
                {
                    _inString = true;
                }
                else if (b == (byte)'{')
                {
                    _depth++;
                }
                else if (b == (byte)'}' && --_depth == 0)
                {
                    var message = _message.GetBuffer().AsSpan(0, (int)_message.Length);
                    if (message.EndsWith(RaidEnding) || message.EndsWith(PlayerEnding))
                    {
                        found.Add(message.ToArray());
                    }
                    _message.SetLength(0);
                }
                if (_message.Length > MaxMessage)
                {
                    _message.SetLength(0);
                    (_depth, _inString, _escaped) = (0, false, false);
                }
            }
            return found;
        }
    }

    /// <summary>The character and the raid in a raid message; null if it isn't one that can be read.</summary>
    public static (string Character, List<RaidMember> Members)? ReadRaid(byte[] message)
    {
        try
        {
            using var outer = JsonDocument.Parse(message);
            var character = outer.RootElement.GetProperty("character").GetString();
            using var data = JsonDocument.Parse(outer.RootElement.GetProperty("data").GetString() ?? "[]");
            var members = new List<RaidMember>();
            foreach (var m in data.RootElement.EnumerateArray())
            {
                var name = m.GetProperty("name").GetString();
                var type = m.GetProperty("class").GetString();
                if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(type) &&
                    int.TryParse(m.GetProperty("level").GetString(), out var level))
                {
                    // The raid window's group (0 ungrouped) and "Raid Leader" or "Group Leader".
                    int? group = m.TryGetProperty("group", out var g) && int.TryParse(g.GetString(), out var number) ? number : null;
                    var rank = m.TryGetProperty("rank", out var r) ? r.GetString() : null;
                    members.Add(new RaidMember(name, level, type, group, string.IsNullOrEmpty(rank) ? null : rank, Permille(m)));
                }
            }
            return string.IsNullOrEmpty(character) || members.Count == 0 ? null : (character, members);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return null;
        }
    }

    /// <summary>A number in Zeal's JSON, whether it wrote it as a number or as text.</summary>
    static int? Number(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var v)
            ? v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n
              : v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out var t) ? t : null
            : null;

    /// <summary>
    /// A raider's hit points in thousandths, from the raid list (only with /pipeverbose on, and only for raiders in
    /// your zone). Another player's HP is only a percentage to the game; yours is exact: either way it's a share of the maximum.
    /// </summary>
    static int? Permille(JsonElement member) =>
        Number(member, "hp_current") is { } current && Number(member, "hp_max") is > 0 and var max
            ? (int)Math.Clamp(current * 1000L / max, 0, 1000) : null;

    /// <summary>
    /// The character and its NPC target from a player message: null for a message that can't be read, and a null
    /// target when nothing, or a player or a corpse, is targeted. Nothing else in the message is read.
    /// </summary>
    public static (string Character, PlayerTarget? Target)? ReadPlayer(byte[] message)
    {
        try
        {
            using var outer = JsonDocument.Parse(message);
            var character = outer.RootElement.GetProperty("character").GetString();
            if (string.IsNullOrEmpty(character))
            {
                return null;
            }
            using var data = JsonDocument.Parse(outer.RootElement.GetProperty("data").GetString() ?? "{}");
            var d = data.RootElement;
            var name = d.TryGetProperty("target_name", out var n) ? n.GetString() : null;
            // 1 is an NPC; players (0) and corpses (2, 3) aren't wanted.
            if (string.IsNullOrWhiteSpace(name) || Number(d, "target_type") != 1)
            {
                return (character, null);
            }
            return (character, new PlayerTarget(name.Trim(), Number(d, "target_level") ?? 0, Number(d, "target_class") ?? 0,
                Number(d, "target_race") ?? 0, Number(d, "zone") ?? 0, Number(d, "target_id") ?? 0));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Connects to a game's Zeal pipe and gives each raid list to <paramref name="raid"/> until it closes.</summary>
    public static async Task ReadAsync(int processId, Action connected, Action<string, List<RaidMember>> raid, CancellationToken stop,
        Action<string, PlayerTarget?>? player = null)
    {
        await using var pipe = new NamedPipeClientStream(".", "zeal_" + processId, PipeDirection.In, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(2000, stop);
        connected();
        var splitter = new Splitter();
        var buffer = new byte[64 * 1024];
        int read;
        while ((read = await pipe.ReadAsync(buffer, stop)) > 0)
        {
            foreach (var message in splitter.Feed(buffer, read))
            {
                if (message.AsSpan().EndsWith(PlayerEnding))
                {
                    if (player != null && ReadPlayer(message) is { } me)
                    {
                        player(me.Character, me.Target);
                    }
                }
                else if (ReadRaid(message) is { } found)
                {
                    raid(found.Character, found.Members);
                }
            }
        }
    }
}
