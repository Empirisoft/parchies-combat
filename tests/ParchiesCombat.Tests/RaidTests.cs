using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace ParchiesCombat.Tests;

/// <summary>Zeal's pipe: raid lists are read out of the stream, and nothing else in it is.</summary>
public sealed class RaidTests
{
    /// <summary>A message laid out as Zeal writes it: fields in name order, the type last.</summary>
    static string Message(int type, string data) =>
        $"{{\"character\":\"Aaa\",\"data\":{JsonSerializer.Serialize(data)},\"data_len\":{data.Length},\"type\":{type}}}";

    const string Raid = """[{"class":"Cleric","group":"1","level":"65","name":"Aaa","rank":"Raid Leader"},{"class":"Shadow Knight","group":"0","level":"60","name":"Bbb","rank":""}]""";

    static List<(string Character, List<RaidMember> Members)> Read(string stream, int chunk)
    {
        var splitter = new ZealPipe.Splitter();
        var bytes = Encoding.UTF8.GetBytes(stream);
        var found = new List<(string, List<RaidMember>)>();
        for (var i = 0; i < bytes.Length; i += chunk)
        {
            var part = bytes.Skip(i).Take(chunk).ToArray();
            found.AddRange(splitter.Feed(part, part.Length).Select(m => ZealPipe.ReadRaid(m)!.Value));
        }
        return found;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(100_000)]
    public void Raid_lists_are_picked_out_of_the_stream_however_it_arrives(int chunk)
    {
        // Chat that looks like it wants to be a raid list stays chat.
        var chat = Message(0, """{"type":8,"text":"Bbb tells you, '} {\"type\":5}'"}""");
        var found = Read(chat + Message(5, Raid) + chat + Message(5, Raid), chunk);

        Assert.Equal(2, found.Count);
        Assert.Equal("Aaa", found[0].Character);
        Assert.Equal([new RaidMember("Aaa", 65, "Cleric", 1, "Raid Leader"), new RaidMember("Bbb", 60, "Shadow Knight", 0)], found[0].Members);
    }

    [Fact]
    public async Task The_pipe_is_read_until_the_game_closes_it()
    {
        var id = Random.Shared.Next(1_000_000, int.MaxValue);
        await using var server = new NamedPipeServerStream("zeal_" + id, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var lists = new List<int>();
        var reading = ZealPipe.ReadAsync(id, () => { }, (_, members) => lists.Add(members.Count), CancellationToken.None);

        await server.WaitForConnectionAsync();
        await server.WriteAsync(Encoding.UTF8.GetBytes(Message(5, Raid)));
        await server.FlushAsync();
        server.Dispose();
        await reading.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal([2], lists);
    }
}
