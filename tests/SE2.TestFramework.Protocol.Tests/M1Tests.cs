using System.CommandLine;
using System.Text.Json;
using SE2.TestFramework.Agent;
using SE2.TestFramework.Cli;
using SE2.TestFramework.Client;
using SE2.TestFramework.Protocol;
using Xunit;

namespace SE2.TestFramework.Protocol.Tests;

public class SelectorTests
{
    [Theory]
    [InlineData("id:45:1", SelectorKind.Id, "45:1")]
    [InlineData("45:1", SelectorKind.Id, "45:1")]
    [InlineData("name:Blue Ship", SelectorKind.Name, "Blue Ship")]
    [InlineData("name:\"Blue Ship\"", SelectorKind.Name, "Blue Ship")]
    [InlineData("Blue Ship", SelectorKind.Name, "Blue Ship")]
    [InlineData("player:local", SelectorKind.LocalPlayer, "local")]
    [InlineData("PLAYER:LOCAL", SelectorKind.LocalPlayer, "local")]
    [InlineData("  name:Rover  ", SelectorKind.Name, "Rover")]
    public void Parses(string text, SelectorKind kind, string value)
    {
        var s = EntitySelector.Parse(text);
        Assert.Equal(kind, s.Kind);
        Assert.Equal(value, s.Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("id:abc")]
    [InlineData("id:45")]
    [InlineData("name:")]
    [InlineData("player:bob")]
    public void Rejects(string text)
    {
        Assert.Throws<FormatException>(() => EntitySelector.Parse(text));
        Assert.False(EntitySelector.TryParse(text, out _));
    }

    [Theory]
    [InlineData("45:1")]
    [InlineData("name:Blue Ship")]
    [InlineData("player:local")]
    public void ToString_round_trips(string text)
    {
        var s = EntitySelector.Parse(text);
        Assert.Equal(s, EntitySelector.Parse(s.ToString()));
    }

    [Fact]
    public void Unknown_prefix_is_a_name() =>
        Assert.Equal(SelectorKind.Name, EntitySelector.Parse("ship:thing").Kind);
}

public class WaitConditionTests
{
    [Fact]
    public void Valid_conditions_pass()
    {
        Assert.Null(new WaitCondition { Kind = "exists", Entity = "name:A" }.Validate());
        Assert.Null(new WaitCondition { Kind = "gone", Entity = "1:1" }.Validate());
        Assert.Null(new WaitCondition { Kind = "near", Entity = "player:local", Point = Vec3.Zero, Radius = 5 }.Validate());
        Assert.Null(new WaitCondition { Kind = "slow", Entity = "name:A", MaxSpeed = 0.1 }.Validate());
        Assert.Null(new WaitCondition { Kind = "fast", Entity = "name:A", MinSpeed = 10 }.Validate());
    }

    [Fact]
    public void Missing_fields_are_reported()
    {
        Assert.Contains("Unknown", new WaitCondition { Kind = "soon", Entity = "name:A" }.Validate());
        Assert.Contains("selector", new WaitCondition { Kind = "exists", Entity = "" }.Validate());
        Assert.Contains("near", new WaitCondition { Kind = "near", Entity = "name:A", Radius = 5 }.Validate());
        Assert.Contains("near", new WaitCondition { Kind = "near", Entity = "name:A", Point = Vec3.Zero, Radius = 0 }.Validate());
        Assert.Contains("slow", new WaitCondition { Kind = "slow", Entity = "name:A" }.Validate());
        Assert.Contains("fast", new WaitCondition { Kind = "fast", Entity = "name:A", MinSpeed = 0 }.Validate());
    }
}

public class M1MessageTests
{
    private static T RoundTrip<T>(T value) =>
        JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Json.Options), Json.Options)!;

    [Fact]
    public void Messages_round_trip()
    {
        var spawn = RoundTrip(new SpawnParams { Blueprint = "Rover", Position = new Vec3(1, 2, 3), Name = "T1" });
        Assert.Equal("Rover", spawn.Blueprint);
        Assert.Equal(new Vec3(1, 2, 3), spawn.Position);

        var wait = RoundTrip(new WaitParams { Condition = new WaitCondition { Kind = "near", Entity = "player:local", Point = new Vec3(0, 1, 0), Radius = 2 }, TimeoutMs = 500 });
        Assert.Equal("near", wait.Condition.Kind);
        Assert.Equal(2, wait.Condition.Radius);

        var player = RoundTrip(new PlayerInfo { Name = "Player One", Seated = true, Character = new EntityInfo { Id = "1:1", Velocity = new Vec3(0, 0, 1) } });
        Assert.True(player.Seated);
        Assert.Equal(new Vec3(0, 0, 1), player.Character!.Velocity);

        var tp = RoundTrip(new TeleportParams { To = "name:Base", Offset = new Vec3(0, 20, 0) });
        Assert.Null(tp.Position);
        Assert.Equal("name:Base", tp.To);
    }

    [Fact]
    public void Nulls_are_omitted_on_the_wire()
    {
        string json = JsonSerializer.Serialize(new EntityInfo { Id = "1:1", TypeName = "CubeGrid" }, Json.Options);
        Assert.DoesNotContain("velocity", json);
        Assert.DoesNotContain("orientation", json);
    }
}

public sealed class SaveScannerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "se2tf-tests-" + Guid.NewGuid().ToString("N"));

    public SaveScannerTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void MakeSave(string folder, string? displayName, DateTime written)
    {
        string dir = Path.Combine(_root, "saves", folder);
        Directory.CreateDirectory(dir);
        string meta = displayName == null ? "{ broken" :
            "{\"$Type\":\"x\",\"$Value\":{\"Meta\":{\"DisplayName\":\"" + displayName + "\"}}}";
        File.WriteAllText(Path.Combine(dir, ".container-info"), meta);
        string save = Path.Combine(dir, "savegame.vrb");
        File.WriteAllText(save, "");
        File.SetLastWriteTimeUtc(save, written);
    }

    [Fact]
    public void Lists_saves_newest_first_with_display_names()
    {
        MakeSave("Old World", "Old World", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        MakeSave("New_World_2", "New World", new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc));
        MakeSave("Broken", null, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Directory.CreateDirectory(Path.Combine(_root, "saves", ".index"));
        Directory.CreateDirectory(Path.Combine(_root, "saves", "NoInfo"));

        var saves = SaveScanner.ListSaves(Path.Combine(_root, "saves"));

        Assert.Equal(new[] { "New_World_2", "Old World", "Broken" }, saves.Select(s => s.Key));
        Assert.Equal("New World", saves[0].Name);
        Assert.Equal("Broken", saves[2].Name); // unreadable metadata falls back to the folder name
        Assert.All(saves, s => Assert.Equal("save", s.Kind));
        Assert.Same(saves[0], SaveScanner.Find(saves, "new world"));
        Assert.Same(saves[1], SaveScanner.Find(saves, "OLD WORLD"));
        Assert.Null(SaveScanner.Find(saves, "missing"));
    }

    [Fact]
    public void Lists_playable_scenarios_only()
    {
        foreach (var name in new[] { "EmptyWorld", "Survival", "SurvivalSource_OBSOLETE", "MasterWorldEditSource", "CRF" })
            Directory.CreateDirectory(Path.Combine(_root, "worlds", name));

        var scenarios = SaveScanner.ListScenarios(Path.Combine(_root, "worlds"));

        Assert.Equal(new[] { "CRF", "EmptyWorld", "Survival" }, scenarios.Select(s => s.Key));
    }

    [Fact]
    public void Missing_folders_give_empty_lists()
    {
        Assert.Empty(SaveScanner.ListSaves(Path.Combine(_root, "nope")));
        Assert.Empty(SaveScanner.ListScenarios(Path.Combine(_root, "nope")));
    }

    private void MakeBlueprint(string folder, string json)
    {
        string dir = Path.Combine(_root, "bp", folder);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, ".container-info"), json);
    }

    [Fact]
    public void Lists_blueprints_with_title_and_counts()
    {
        MakeBlueprint("rover_1", "{\"$Value\":{\"Meta\":{\"BaseMetadata\":{\"Title\":\"Rover\"},\"BlockCount\":42,\"PCU\":900}}}");
        MakeBlueprint("bare", "{\"$Value\":{\"Meta\":{\"BaseMetadata\":null,\"BlockCount\":3}}}");
        MakeBlueprint("broken", "{ nope");
        Directory.CreateDirectory(Path.Combine(_root, "bp", "no-info"));
        Directory.CreateDirectory(Path.Combine(_root, "bp", ".hidden"));

        var list = SaveScanner.ListBlueprints(Path.Combine(_root, "bp"));

        Assert.Equal(new[] { "bare", "broken", "rover_1" }, list.Select(b => b.Key));
        var rover = list.Single(b => b.Key == "rover_1");
        Assert.Equal("Rover", rover.Name);
        Assert.Equal(42, rover.Blocks);
        Assert.Equal(900, rover.Pcu);
        Assert.Equal(3, list.Single(b => b.Key == "bare").Blocks);
        Assert.Null(list.Single(b => b.Key == "broken").Blocks);
        Assert.Same(rover, SaveScanner.FindBlueprint(list, "rover"));
        Assert.Same(rover, SaveScanner.FindBlueprint(list, "ROVER_1"));
        Assert.Empty(SaveScanner.ListBlueprints(Path.Combine(_root, "none")));
    }

    [Fact]
    public void Scenarios_dir_is_next_to_game2()
    {
        string game2 = Path.Combine(_root, "SpaceEngineers2", "Game2");
        Assert.Equal(Path.Combine(_root, "SpaceEngineers2", "GameData", "Vanilla", "Worlds"), SaveScanner.DefaultScenariosDir(game2));
    }
}

/// <summary>M1 client methods against the real RpcServer with test-double handlers.</summary>
public sealed class M1ClientTests : IDisposable
{
    private readonly RpcServer _server = new();
    private object? _lastParams;

    public M1ClientTests()
    {
        _server.Register(Methods.EntitiesGet, (req, _) =>
        {
            var p = req.ParamsAs<EntitySelectorParams>();
            _lastParams = p;
            return p.Selector == "name:Missing"
                ? throw new RpcException(ErrorCodes.NotFound, "No entity matches name:Missing.")
                : Task.FromResult<object?>(new EntityInfo { Id = "7:1", TypeName = "CubeGrid", DisplayName = "Blue Ship" });
        });
        _server.Register(Methods.PlayerTeleport, (req, _) =>
        {
            _lastParams = req.ParamsAs<TeleportParams>();
            return Task.FromResult<object?>(new TeleportResult { Ok = true });
        });
        _server.Register(Methods.SimStep, (req, _) =>
            Task.FromResult<object?>(new SimState { Paused = true, Tick = req.ParamsAs<SimStepParams>().Frames }));
        _server.Register(Methods.WaitUntil, async (req, _) =>
        {
            var p = req.ParamsAs<WaitParams>();
            await Task.Delay(1500); // longer than the client's 1 s default timeout
            return new WaitResult { Met = true, ElapsedMs = 1500, Detail = p.Condition.Kind };
        });
        _server.Register(Methods.SimState, async (_, _) =>
        {
            await Task.Delay(3000);
            return new SimState();
        });
        _server.Start(ClientTests.FreePort(), attempts: 100);
    }

    private Se2Client NewClient() =>
        new(new EndpointInfo { Port = _server.Port, Token = _server.Token, Pid = Environment.ProcessId }, timeout: TimeSpan.FromSeconds(1));

    [Fact]
    public async Task Get_normalises_the_selector_and_maps_not_found()
    {
        using var client = NewClient();
        var e = await client.GetEntityAsync("Blue Ship");
        Assert.Equal("7:1", e.Id);
        Assert.Equal("name:Blue Ship", ((EntitySelectorParams)_lastParams!).Selector);

        var ex = await Assert.ThrowsAsync<Se2RpcException>(() => client.GetEntityAsync("name:Missing"));
        Assert.Equal(ErrorCodes.NotFound, ex.Code);
        await Assert.ThrowsAsync<FormatException>(() => client.GetEntityAsync("id:x"));
    }

    [Fact]
    public async Task Teleport_to_sends_selector_and_offset()
    {
        using var client = NewClient();
        await client.TeleportPlayerToAsync("name:Base", new Vec3(0, 20, 0));
        var p = (TeleportParams)_lastParams!;
        Assert.Equal("name:Base", p.To);
        Assert.Equal(new Vec3(0, 20, 0), p.Offset);
        Assert.Null(p.Position);
    }

    [Fact]
    public async Task Step_passes_frames()
    {
        using var client = NewClient();
        Assert.Equal(5, (await client.StepAsync(5)).Tick);
    }

    [Fact]
    public async Task Wait_stretches_the_timeout_past_the_client_default()
    {
        using var client = NewClient();
        var r = await client.WaitUntilAsync(new WaitCondition { Kind = "exists", Entity = "name:A" }, timeoutMs: 2000);
        Assert.True(r.Met);
        Assert.Equal("exists", r.Detail);
    }

    [Fact]
    public async Task Wait_rejects_bad_conditions_before_sending()
    {
        using var client = NewClient();
        await Assert.ThrowsAsync<ArgumentException>(() => client.WaitUntilAsync(new WaitCondition { Kind = "near", Entity = "name:A" }));
    }

    [Fact]
    public async Task Slow_reply_is_a_clean_timeout()
    {
        using var client = NewClient();
        var ex = await Assert.ThrowsAsync<Se2RpcException>(() => client.GetSimStateAsync());
        Assert.Equal(ErrorCodes.EngineTimeout, ex.Code);
    }

    public void Dispose() => _server.Dispose();
}

// ---------------------------------------------------------------- CLI arguments

public class EntityArgsTests
{
    private static ParseResult Line(params string[] argv) => CommandLine.Parse(argv);

    [Fact]
    public void Entities_takes_filters()
    {
        Assert.Equal(new EntitiesQueryParams { Limit = 200 }, EntityArgs.Query(Line("entities")));
        foreach (string[] near in new[] { new[] { "-5,0,-1.5" }, ["-5", "0", "-1.5"] })
            Assert.Equal(
                new EntitiesQueryParams { TypeContains = "component:Thruster", Selector = "name:X", Near = new Vec3(-5, 0, -1.5), Radius = 20, Limit = 3, IncludeComponents = true, IncludeChildren = true },
                EntityArgs.Query(Line(["entities", "--type", "component:Thruster", "--select", "name:X", "--near", .. near, "--radius", "20", "--limit", "3", "--components", "--children"])));
        Assert.Throws<FormatException>(() => EntityArgs.Query(Line("entities", "--near", "1,2,3")));
        Assert.Throws<FormatException>(() => EntityArgs.Query(Line("entities", "--radius", "5")));
        Assert.Contains("--limit", Assert.Throws<FormatException>(() => Line("entities", "--limit", "many")).Message);
    }

    [Fact]
    public void Teleport_to_a_point_or_an_entity()
    {
        Assert.Equal(new TeleportParams { Position = new Vec3(-5, 0, -1.5) }, EntityArgs.Teleport(Line("teleport", "-5", "0", "-1.5")));
        Assert.Equal(new TeleportParams { Position = new Vec3(1, -8, .5) }, EntityArgs.Teleport(Line("teleport", "1", "2", "--offset", "0", "-10", "0", "--json", ".5")));
        Assert.Equal(new TeleportParams { To = "name:Blue Ship", Offset = new Vec3(0, 5, 0) }, EntityArgs.Teleport(Line("teleport", "--to", "name:\"Blue Ship\"", "--offset", "0,5,0")));
        Assert.Throws<FormatException>(() => EntityArgs.Teleport(Line("teleport")));
        Assert.Throws<FormatException>(() => EntityArgs.Teleport(Line("teleport", "1", "2")));
        Assert.Throws<FormatException>(() => EntityArgs.Teleport(Line("teleport", "1", "2", "x")));
        Assert.Throws<FormatException>(() => EntityArgs.Teleport(Line("teleport", "1", "2", "3", "--to", "5:1")));
    }

    [Theory]
    [InlineData("id:45:1", "45:1")]
    [InlineData("name:Blue Ship", "name:\"Blue Ship\"")]
    [InlineData("name:Blue Ship", "name:Blue", "Ship")]
    [InlineData("name:Red: One", "name:Red: One")]
    [InlineData("name:list set", "name:list", "set")]
    [InlineData("player:local", "player:local")]
    public void Get_and_delete_take_a_selector(string expected, params string[] words)
    {
        Assert.Equal(expected, EntityArgs.Entity(Line(["get", .. words, "--components"]), "get"));
        Assert.Equal(expected, EntityArgs.Entity(Line(["delete", .. words]), "delete"));
    }

    [Fact]
    public void Get_needs_a_selector() =>
        Assert.StartsWith("get needs an entity selector", Assert.Throws<FormatException>(() => EntityArgs.Entity(Line("get"), "get")).Message);

    [Fact]
    public void Wait_has_a_condition()
    {
        Assert.Equal(new WaitParams { Condition = new WaitCondition { Kind = "exists", Entity = "name:Blue Ship" }, TimeoutMs = 10_000 },
            EntityArgs.Wait(Line("wait", "EXISTS", "Blue", "Ship")));
        Assert.Equal(new WaitParams { Condition = new WaitCondition { Kind = "near", Entity = "player:local", Point = new Vec3(1, -2, 3), Radius = 5 }, TimeoutMs = 2500 },
            EntityArgs.Wait(Line("wait", "near", "player:local", "--point", "1", "-2", "3", "--radius", "5", "--for", "2.5")));
        Assert.Equal(0.1, EntityArgs.Wait(Line("wait", "slow", "5:1", "--max", "0.1")).Condition.MaxSpeed);
        Assert.Equal(9, EntityArgs.Wait(Line("wait", "fast", "5:1", "--min", "9")).Condition.MinSpeed);
        Assert.Throws<FormatException>(() => EntityArgs.Wait(Line("wait", "exists")));
        Assert.Throws<FormatException>(() => EntityArgs.Wait(Line("wait", "near", "5:1")));
        Assert.Throws<FormatException>(() => EntityArgs.Wait(Line("wait", "soon", "5:1")));
    }

    [Fact]
    public void Blueprints_lists_or_creates()
    {
        Assert.Equal("blueprints", Line("blueprints").CommandResult.Command.Name);
        Assert.Equal("list", Line("blueprints", "list").CommandResult.Command.Name);
        Assert.Equal(("name:Blue Ship", "Copy"), EntityArgs.CreateBlueprint(Line("blueprints", "create", "Blue", "Ship", "--name", "Copy")));
        Assert.Contains("--name", Assert.Throws<FormatException>(() => EntityArgs.CreateBlueprint(Line("blueprints", "create", "5:1"))).Message);
        Assert.Throws<FormatException>(() => EntityArgs.CreateBlueprint(Line("blueprints", "create", "--name", "Copy")));
        Assert.Throws<FormatException>(() => Line("blueprints", "remove"));
    }

    [Fact]
    public void Spawn_needs_a_blueprint_and_a_place()
    {
        var expected = new SpawnParams { Blueprint = "Big Ship", Position = new Vec3(-136, 83, 220), Name = "Ship" };
        Assert.Equal(expected, EntityArgs.Spawn(Line("spawn", "--blueprint", "Big Ship", "--at", "-136,83,220", "--name", "Ship")));
        Assert.Equal(expected, EntityArgs.Spawn(Line("spawn", "Big", "--at", "-136", "83", "220", "Ship", "--name", "Ship")));
        Assert.Contains("--blueprint", Assert.Throws<FormatException>(() => EntityArgs.Spawn(Line("spawn", "--at", "1,2,3"))).Message);
        Assert.Contains("--at", Assert.Throws<FormatException>(() => EntityArgs.Spawn(Line("spawn", "Ship"))).Message);
        Assert.Contains("--at", Assert.Throws<FormatException>(() => EntityArgs.Spawn(Line("spawn", "Ship", "--at", "1", "2"))).Message);
    }
}
