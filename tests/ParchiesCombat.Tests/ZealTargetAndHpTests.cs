using System.Text;
using System.Text.Json;

namespace ParchiesCombat.Tests;

/// <summary>Hit points in the raid list, and the NPC target in the player message: all that is read of either.</summary>
public sealed class ZealTargetAndHpTests
{
    static byte[] Message(int type, string data) => Encoding.UTF8.GetBytes(
        $"{{\"character\":\"Aaa\",\"data\":{JsonSerializer.Serialize(data)},\"data_len\":{data.Length},\"type\":{type}}}");

    [Fact]
    public void Raid_hit_points_become_thousandths_of_the_maximum_and_are_missing_for_those_not_in_the_zone()
    {
        var raid = """[{"class":"Cleric","group":"1","hp_current":50,"hp_max":100,"level":"65","name":"Aaa","rank":""},{"class":"Warrior","group":"1","hp_current":"3","hp_max":"4","level":"60","name":"Bbb","rank":""},{"class":"Rogue","group":"0","level":"60","name":"Ccc","rank":""}]""";
        var read = ZealPipe.ReadRaid(Message(5, raid))!.Value.Members;

        Assert.Equal([500, 750, null], read.Select(m => m.Hp));
    }

    [Fact]
    public void An_npc_target_is_read_with_the_games_own_numbers()
    {
        var player = """{"zone":32,"target_id":1234,"target_name":"Lord_Nagafen","target_type":1,"target_level":55,"target_class":1,"target_race":49,"location":{"x":1,"y":2,"z":3}}""";

        Assert.Equal(("Aaa", new PlayerTarget("Lord_Nagafen", 55, 1, 49, 32, 1234)), ZealPipe.ReadPlayer(Message(3, player))!.Value);
    }

    [Theory]
    [InlineData("""{"zone":32}""")]
    [InlineData("""{"zone":32,"target_id":9,"target_name":"Bob","target_type":0,"target_level":60}""")]
    [InlineData("""{"zone":32,"target_id":9,"target_name":"a gnoll's corpse","target_type":2,"target_level":10}""")]
    public void No_target_a_player_or_a_corpse_is_no_target(string player) =>
        Assert.Null(ZealPipe.ReadPlayer(Message(3, player))!.Value.Target);

    [Fact]
    public void Player_messages_come_out_of_the_stream_but_other_types_still_do_not()
    {
        var splitter = new ZealPipe.Splitter();
        var bytes = Message(3, """{"zone":1}""").Concat(Message(8, "x")).Concat(Message(5, """[{"class":"Cleric","level":"1","name":"Aaa"}]""")).ToArray();

        Assert.Equal(2, splitter.Feed(bytes, bytes.Length).Count());
    }
}
