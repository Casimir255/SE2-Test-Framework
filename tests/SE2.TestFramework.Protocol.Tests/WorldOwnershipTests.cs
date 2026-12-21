using System.Text.Json;
using SE2.TestFramework.Agent;
using SE2.TestFramework.Client;
using Xunit;

namespace SE2.TestFramework.Protocol.Tests;

/// <summary>Whose world is open, and calls that are meant for one world only. The game's objects are stand-ins here.</summary>
public class WorldOwnershipTests
{
    private const string Save = "Key 1", Scenario = "$Content:EmptyWorld";
    private readonly WorldOwnership _own = new();
    private readonly object _ours = new(), _players = new();

    [Fact]
    public void The_agents_load_is_its_own_once_the_game_says_what_it_is()
    {
        _own.Claim(_ours, Scenario);
        Assert.True(_own.IsOwnLoad(_ours));
        Assert.False(_own.Owns(_ours, null)); // still loading, or the game doesn't say
        Assert.True(_own.Owns(_ours, Scenario.ToLowerInvariant()));
        Assert.False(_own.Owns(null, null));
        _own.Release();
        Assert.False(_own.Owns(_ours, Scenario));
    }

    [Fact]
    public void A_world_the_player_opens_instead_is_theirs_also_the_same_save()
    {
        _own.Claim(_ours, Save);
        Assert.False(_own.IsOwnLoad(_players));
        Assert.False(_own.Owns(_players, "Key 2"));
        Assert.False(_own.Owns(_players, Save));
    }

    [Fact]
    public void Saved_as_the_players_own_it_stays_theirs()
    {
        _own.Claim(_ours, Scenario);
        Assert.False(_own.Owns(_ours, "My Base"));
        Assert.False(_own.IsOwnLoad(_ours)); // it autosaves again
        Assert.False(_own.Owns(_ours, Scenario));
    }

    [Fact]
    public void A_call_for_one_world_is_refused_in_any_other()
    {
        _own.Claim(_ours, Save);
        string id = _own.IdOf(_ours);
        Assert.Equal(id, _own.IdOf(_ours));
        Assert.Null(_own.Refusal(id, _ours, Save));
        foreach (var refusal in new[]
        {
            _own.Refusal(id, null, null),
            _own.Refusal(id, _players, Save),
            _own.Refusal(_own.IdOf(_players), _players, Save), // the right one, but the player's
            _own.Refusal(id, _ours, "My Base"),
        })
            Assert.Equal(ErrorCodes.WorldChanged, refusal!.Code);
    }

    [Theory]
    [InlineData(false, "", false, "", false, false)]
    [InlineData(false, "", true, "a", false, true)]
    [InlineData(true, "a", true, "a", false, false)]
    [InlineData(true, "a", false, "", true, false)]
    [InlineData(true, "a", true, "b", true, true)] // straight from one world into another
    public void Worlds_come_and_go(bool had, string before, bool has, string now, bool gone, bool came) =>
        Assert.Equal((gone, came), WorldOwnership.Change(had, string.Intern(before), has, string.Intern(now)));

    // ---- loading ----

    private static bool Done(WorldLoadLook look) => WorldLoading.IsDone(look, "My Base", Save);

    private static RpcException Fails(WorldLoadLook look) => Assert.Throws<RpcException>(() => Done(look));

    [Fact]
    public void A_load_is_done_when_the_wanted_world_is_up()
    {
        var look = new WorldLoadLook { Own = true };
        Assert.False(Done(look));
        Assert.False(Done(look with { Up = TimeSpan.FromSeconds(1) })); // the id comes a little later
        Assert.True(Done(look with { Up = TimeSpan.FromSeconds(1), Container = "key 1" }));
    }

    [Fact]
    public void Any_other_world_is_the_players_and_stays_open()
    {
        var up = new WorldLoadLook { Own = true, Up = TimeSpan.FromSeconds(1) };
        foreach (var look in new[] { new WorldLoadLook(), up with { Own = false, Container = Save }, up with { Container = "Key 2" }, up with { Up = WorldLoading.ContainerPatience } })
        {
            RpcException ex = Fails(look);
            Assert.Equal(ErrorCodes.WorldChanged, ex.Code);
            Assert.Contains("stays open", ex.Message);
        }
    }

    [Fact]
    public void A_failed_load_ends_at_once_with_the_games_error()
    {
        RpcException ex = Fails(new WorldLoadLook { Own = true, Error = "Bad definition X" });
        Assert.Contains("Bad definition X", ex.Message);
        Assert.Contains("error dialog", ex.Message);
        Assert.DoesNotContain("error dialog", Fails(new WorldLoadLook { AtMenu = true, Error = "Bad definition X" }).Message);
        Assert.Contains("went back to the main menu", Fails(new WorldLoadLook { AtMenu = true }).Message);
    }

    [Fact]
    public void The_games_error_is_found_in_its_log()
    {
        var log = new LogBuffer();
        void Line(string text) => log.Add("game", "info", text, LogBuffer.ClassifyPlainLine(text));
        string? Error(long since = 0) => WorldLoading.ErrorIn(log.Read(new LogReadParams { Since = since, Limit = int.MaxValue }).Entries);

        Line("Exception occurred: Old.Exception: something else");
        Assert.Null(Error());
        Line("Loading of save 'Key 1' ended with exception.");
        Assert.Equal("Loading of save 'Key 1' ended with exception.", Error());
        Line("Exception occurred: Keen.DefinitionLoadingException: The definition X is broken\r\n   at Keen.A.B()\r\n --- End of stack trace");
        Line("End of NOT FATAL exception");
        Assert.Equal("Keen.DefinitionLoadingException: The definition X is broken", Error());
        Assert.Null(Error(log.Mark));
        for (int i = 1; i <= 4; i++)
            Line($"During definition validation of definition \"Prefab:{i} MyMod\\Lamp.def\". Member $Root:\n\tExpected FooBuilder");
        Assert.StartsWith("During definition validation of definition \"Prefab:1 MyMod\\Lamp.def\". Member $Root: Expected FooBuilder", Error());
        Assert.Contains("1 more", Error());
        Assert.EndsWith("The definition X is broken)", Error());
        Assert.True(WorldLoading.Short(new string('x', 5000)).Length < 1000);
    }

    [Fact]
    public async Task An_engine_that_does_not_answer_means_not_yet()
    {
        int looks = 0;
        Task<bool> Look() => ++looks < 3 ? throw new RpcException(ErrorCodes.EngineTimeout, "busy") : Task.FromResult(true);
        Assert.True(await WorldLoading.UntilAsync(Look, TimeSpan.FromSeconds(30), TimeSpan.Zero));
        Assert.Equal(3, looks);
        Assert.False(await WorldLoading.UntilAsync(() => Task.FromResult(false), TimeSpan.Zero, TimeSpan.Zero));
        await Assert.ThrowsAsync<RpcException>(() => WorldLoading.UntilAsync(() => throw new RpcException(ErrorCodes.WorldChanged, "x"), TimeSpan.FromSeconds(30), TimeSpan.Zero));
    }

    // ---- the request's world ----

    [Fact]
    public async Task The_agent_refuses_a_call_for_another_world_before_the_handler_runs()
    {
        var ran = new List<string?>();
        using var rpc = new RpcServer { CheckWorld = id => id == "w1" ? Task.CompletedTask : throw new RpcException(ErrorCodes.WorldChanged, "another world") };
        rpc.Register("test", async (_, _) =>
        {
            await Task.Yield();
            ran.Add(ExpectedWorld.Id);
            return "ok";
        });
        async Task<int?> Call(string? world) =>
            (await rpc.HandleAsync(JsonSerializer.Serialize(JsonRpcRequest.Create(1, "test") with { World = world }, Json.Options))).Error?.Code;

        Assert.Null(await Call("w1"));
        Assert.Equal(ErrorCodes.WorldChanged, await Call("w2"));
        Assert.Null(await Call(null));
        Assert.Equal(["w1", null], ran); // it doesn't leak into the next call
        Assert.Null(ExpectedWorld.Id);
        Assert.DoesNotContain("world", JsonSerializer.Serialize(JsonRpcRequest.Create(1, "test"), Json.Options));
    }

    [Fact]
    public async Task The_client_names_its_world_in_every_call()
    {
        using var agent = new FakeAgent();
        var worlds = new List<string?>();
        agent.Respond = r => { worlds.Add(r.World); return null; };
        using var client = new Se2Client(agent.Endpoint);
        using (Se2Client inWorld = client.InWorld("w1"))
        {
            await inWorld.GetWorldStateAsync();
            await inWorld.DeleteEntityAsync("id:1:1");
        }
        await client.GetWorldStateAsync();
        Assert.Equal(["w1", "w1", null], worlds);
    }
}
