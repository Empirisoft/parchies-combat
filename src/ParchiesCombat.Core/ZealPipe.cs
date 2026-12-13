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
    [property: System.Text.Json.Serialization.JsonPropertyName("rank")] string? Rank = null);

/// <summary>
/// Reading Zeal's pipe (\\.\pipe\zeal_&lt;game's process id&gt;). Zeal writes JSON objects one after another, chat
/// among them. Only the raid list is ever decoded: everything else is dropped as soon as its end is found.
/// </summary>
public static class ZealPipe
{
    /// <summary>A message is an object whose last field is its type; type 5 is the raid list.</summary>
    static ReadOnlySpan<byte> RaidEnding => "\"type\":5}"u8;

    /// <summary>Longer than any message Zeal sends: a stream that got out of step starts again.</summary>
    const int MaxMessage = 1024 * 1024;

    /// <summary>Cuts the stream into its objects, keeping only the raid lists.</summary>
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
                    if (message.EndsWith(RaidEnding))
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
                    members.Add(new RaidMember(name, level, type, group, string.IsNullOrEmpty(rank) ? null : rank));
                }
            }
            return string.IsNullOrEmpty(character) || members.Count == 0 ? null : (character, members);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Connects to a game's Zeal pipe and gives each raid list to <paramref name="raid"/> until it closes.</summary>
    public static async Task ReadAsync(int processId, Action connected, Action<string, List<RaidMember>> raid, CancellationToken stop)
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
                if (ReadRaid(message) is { } found)
                {
                    raid(found.Character, found.Members);
                }
            }
        }
    }
}
