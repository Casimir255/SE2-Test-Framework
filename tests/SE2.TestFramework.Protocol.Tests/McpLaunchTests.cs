using System.Text.Json;
using SE2.TestFramework.Agent;
using SE2.TestFramework.Client;
using SE2.TestFramework.Mcp;
using SE2.TestFramework.Mcp.Tools;
using SE2.TestFramework.Mods;
using Xunit;

namespace SE2.TestFramework.Protocol.Tests;

/// <summary>Stands in for the game's process.</summary>
internal sealed class FakeGame : IClosable
{
    public bool ExitsByItself = true;
    public int Closed, Killed;

    public void CloseWindow() => Closed++;
    public Task WaitForExitAsync(CancellationToken ct) => ExitsByItself ? Task.CompletedTask : Task.Delay(Timeout.Infinite, ct);
    public void Kill() => Killed++;
    public void Dispose() { }
}

/// <summary>
/// game_launch and game_close with a stand-in run-game.ps1 and a fake agent and process. Never starts, finds or closes a
/// real game, and doesn't care whether one runs on this PC.
/// </summary>
public sealed class McpLaunchTests : IDisposable
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(30);

    private readonly string _dir = Directory.CreateTempSubdirectory("se2t-launch-").FullName;
    private readonly string? _oldAgentDir = Environment.GetEnvironmentVariable(GameLauncher.AgentDirVariable);
    private readonly FakeAgent _agent = new();
    private readonly FakeGame _process = new();
    private readonly EndpointInfo _endpoint;
    private readonly GameSession _game;
    private readonly GameTools _tools;

    private volatile bool _gameRunning;
    private volatile WorldStateResult _world = new() { State = "loaded", LoadedByAgent = true };
    private volatile Func<JsonRpcRequest, JsonRpcResponse?>? _special;

    public McpLaunchTests()
    {
        string agentDir = Directory.CreateDirectory(PathOf("agent")).FullName;
        Environment.SetEnvironmentVariable(GameLauncher.AgentDirVariable, agentDir);
        // The parameters of the real one. "hold" keeps it building, and next.json is the agent coming up.
        File.WriteAllText(Path.Combine(agentDir, "run-game.ps1"), """
            param([switch]$NoBuild, [switch]$NoLaunch, [string]$World, [string]$Scenario, [string]$Plugins, [string]$ModDirs, [switch]$CrashReports)
            $dir = Split-Path $PSScriptRoot
            Add-Content (Join-Path $dir "runs.txt") ("World=$World Scenario=$Scenario" + $(if ($ModDirs) { " ModDirs=$ModDirs" }))
            while (Test-Path (Join-Path $dir "hold")) { Start-Sleep -Milliseconds 50 }
            if (Test-Path (Join-Path $dir "broken")) { Write-Host "Build failed."; exit 1 }
            if (Test-Path (Join-Path $dir "next.json")) { Copy-Item (Join-Path $dir "next.json") (Join-Path $dir "agent.json") }
            """);
        string game2 = Directory.CreateDirectory(PathOf("SE2", "Game2")).FullName;
        File.WriteAllText(Path.Combine(game2, "Game2.Simulation.dll"), "");
        File.WriteAllText(Path.Combine(agentDir, "Game2Dir.local.props"), $"<Project><PropertyGroup><Game2Dir>{game2}</Game2Dir></PropertyGroup></Project>");
        foreach (string scenario in new[] { "EmptyWorld", "Survival", "Contracts" })
            Directory.CreateDirectory(PathOf("SE2", "GameData", "Vanilla", "Worlds", scenario));
        Directory.CreateDirectory(PathOf("saves", "Key 1"));
        File.WriteAllText(PathOf("saves", "Key 1", ".container-info"), """{"$Value":{"Meta":{"DisplayName":"My Base"}}}""");

        _agent.Respond = r => _special?.Invoke(r) ?? r.Method switch
        {
            Methods.WorldState => JsonRpcResponse.Ok(r.Id, _world),
            Methods.PlayerGet => JsonRpcResponse.Ok(r.Id, new PlayerInfo { Character = new EntityInfo { Id = "1:1" } }),
            _ => null,
        };
        _endpoint = _agent.Endpoint;
        EndpointFile.Write(_endpoint, PathOf("next.json"));
        _game = new GameSession(PathOf("agent.json"))
        {
            IsGameRunning = () => _gameRunning,
            FindGame = _ => _process,
            SavesDir = PathOf("saves"),
            ModIndex = PathOf("ModIndex"),
            ClosePatience = TimeSpan.FromMilliseconds(200),
        };
        _tools = new GameTools(_game);
    }

    public void Dispose()
    {
        // Lets a launch that a failed test left behind end.
        File.Delete(PathOf("hold"));
        SpinWait.SpinUntil(() => !_game.Launching, TimeSpan.FromSeconds(10));
        Environment.SetEnvironmentVariable(GameLauncher.AgentDirVariable, _oldAgentDir);
        _agent.Dispose();
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }

    private string PathOf(params string[] parts) => Path.Combine([_dir, .. parts]);
    private string[] Runs => File.Exists(PathOf("runs.txt")) ? File.ReadAllLines(PathOf("runs.txt")) : [];
    private void Hold() => File.WriteAllText(PathOf("hold"), "");

    private async Task<JsonElement> Status() => JsonDocument.Parse(await _tools.Status(default)).RootElement;

    private Task Launch(TimeSpan? timeout = null, string[]? plugins = null, string? scenario = null, string? world = null, CancellationToken ct = default) =>
        _game.LaunchAsync(plugins, scenario, world, timeout ?? Soon, ct);

    private Task<ToolException> Refused(Func<Task> call) => Assert.ThrowsAsync<ToolException>(call);

    private static async Task Until(Func<bool> done)
    {
        DateTime end = DateTime.UtcNow + Soon;
        while (!done())
        {
            Assert.True(DateTime.UtcNow < end, "It did not happen in time.");
            await Task.Delay(50);
        }
    }

    // ---- launch ----

    [Theory]
    [InlineData(null, null, "World= Scenario=EmptyWorld")]
    [InlineData("survival", null, "World= Scenario=Survival")]
    [InlineData(null, "my base", "World=Key 1 Scenario=")]
    public async Task Launch_starts_the_game_and_owns_it(string? scenario, string? world, string run)
    {
        JsonElement status = JsonDocument.Parse(await _tools.Launch(null, scenario, world, 30, default)).RootElement;

        Assert.Equal(run, Assert.Single(Runs));
        Assert.True(status.GetProperty("startedByThisServer").GetBoolean());
        Assert.Equal("loaded", status.GetProperty("world").GetProperty("state").GetString());
        Assert.False(status.TryGetProperty("launching", out _));
        Assert.Contains("use game_close first", (await Refused(() => Launch())).Message);
    }

    [Fact]
    public async Task With_mods_the_world_is_loaded_after_the_start()
    {
        string mod = TestMod.Create(PathOf("mods"), "MyMod");
        await _tools.Launch(null, "survival", null, 30, [mod], skipLint: true);
        Assert.Equal($"World= Scenario= ModDirs={PathOf("mods")}", Assert.Single(Runs));
        string create = Assert.Single(_agent.Seen, s => s.Method == Methods.WorldCreate).Params;
        Assert.Contains("\"scenario\":\"Survival\"", create);
        Assert.Contains($"\"local:{TestMod.Id}\"", create);
    }

    [Fact]
    public async Task A_mod_that_was_changed_after_its_build_is_said_so()
    {
        string mod = TestMod.Create(PathOf("mods"), "MyMod");
        File.SetLastWriteTimeUtc(Path.Combine(mod, "Assets", "Items", "TestItem.def"), DateTime.UtcNow.AddHours(1));
        JsonElement status = JsonDocument.Parse(await _tools.Launch(null, null, null, 30, [mod], skipLint: true)).RootElement;
        Assert.Contains("changed since", status.GetProperty("launchWarnings")[0].GetString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_late_game_still_gets_its_world_with_the_mods(bool loads)
    {
        string mod = TestMod.Create(PathOf("mods"), "MyMod");
        if (!loads)
            _special = r => r.Method == Methods.WorldCreate ? JsonRpcResponse.Fail(r.Id, ErrorCodes.InternalError, "bad definition") : null;
        File.Delete(PathOf("next.json"));
        ToolException error = await Assert.ThrowsAsync<ToolException>(() => _game.LaunchAsync(null, "survival", null, TimeSpan.FromSeconds(1), default, [mod], skipLint: true));
        Assert.Contains("loaded then too", error.Message);
        EndpointFile.Write(_endpoint, PathOf("agent.json"));

        await Until(() => _game.StartedHere(_endpoint) && !_game.Launching);
        Assert.Contains("\"scenario\":\"Survival\"", Assert.Single(_agent.Seen, s => s.Method == Methods.WorldCreate).Params);
        JsonElement status = await Status();
        if (loads)
            Assert.False(status.TryGetProperty("lastLaunch", out _));
        else
            Assert.Contains($"bad definition. Check game_status in a while. If it stays in the menu, use world_load with scenario \"Survival\" and mods \"local:{TestMod.Id}\"", status.GetProperty("lastLaunch").GetString());
    }

    [Fact]
    public async Task A_mod_the_game_would_not_load_is_refused_before_the_start()
    {
        string mod = TestMod.Create(PathOf("mods"), "MyMod", file: "Other");
        Assert.Contains("rename", (await Assert.ThrowsAsync<ModException>(() => _game.LaunchAsync(null, null, null, Soon, default, [mod], skipLint: true))).Message);
        Assert.Empty(Runs);
    }

    [Theory]
    [InlineData("EmptyWrld", null, "no scenario 'EmptyWrld'. Closest: EmptyWorld, ")]
    [InlineData(null, "My Bse", "no save 'My Bse'. Closest: Key 1 (My Base).")]
    public async Task An_unknown_world_is_refused_before_the_game_starts(string? scenario, string? world, string message)
    {
        Assert.Contains(message, (await Refused(() => Launch(scenario: scenario, world: world))).Message);
        Assert.Empty(Runs);
        Assert.False(_game.Launching);
    }

    [Fact]
    public async Task A_cancelled_launch_goes_on_and_the_game_is_still_ours()
    {
        Hold();
        using var cancel = new CancellationTokenSource();
        Task first = Launch(ct: cancel.Token);
        await Until(() => Runs.Length == 1);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

        Assert.True((await Status()).GetProperty("launching").GetBoolean());
        Assert.Contains("already going on", (await Refused(() => Launch())).Message);
        Assert.Contains("launching", (await Refused(() => _game.CloseAsync(default))).Message);

        File.Delete(PathOf("hold"));
        await Until(() => !_game.Launching);
        Assert.True((await Status()).GetProperty("startedByThisServer").GetBoolean());
        Assert.Single(Runs);
        await _game.CloseAsync(default);
        Assert.Equal((1, 0), (_process.Closed, _process.Killed));

        // And then it can start again.
        File.Delete(PathOf("agent.json"));
        EndpointFile.Write(_endpoint with { StartedAt = _endpoint.StartedAt.AddMinutes(1) }, PathOf("next.json"));
        await Launch();
        Assert.Equal(2, Runs.Length);
    }

    [Fact]
    public async Task A_game_that_comes_up_after_the_timeout_is_still_ours()
    {
        File.Delete(PathOf("next.json"));
        ToolException error = await Refused(() => Launch(TimeSpan.FromSeconds(1)));
        Assert.Contains("did not answer", error.Message);
        Assert.True((await Status()).GetProperty("launching").GetBoolean());
        _gameRunning = true;
        Assert.Contains("already going on", (await Refused(() => Launch())).Message);

        EndpointFile.Write(_endpoint, PathOf("agent.json"));

        await Until(() => _game.StartedHere(_endpoint) && !_game.Launching);
        Assert.False((await Status()).TryGetProperty("lastLaunch", out _));
        await _game.CloseAsync(default);
        Assert.Equal(1, _process.Closed);
    }

    [Fact]
    public async Task A_game_that_never_came_up_can_be_launched_again()
    {
        File.Delete(PathOf("next.json"));
        await Refused(() => Launch(TimeSpan.FromSeconds(1)));
        Assert.True(_game.Launching);

        EndpointFile.Write(_endpoint, PathOf("next.json"));
        await Launch();

        Assert.True(_game.StartedHere(_endpoint));
        Assert.False(_game.Launching);
    }

    [Fact]
    public async Task A_failed_build_is_reported_also_after_the_call()
    {
        File.WriteAllText(PathOf("broken"), "");
        Assert.Contains("Build failed.", (await Assert.ThrowsAsync<InvalidOperationException>(() => Launch())).Message);
        JsonElement status = await Status();
        Assert.False(status.GetProperty("launching").GetBoolean());
        Assert.Contains("Build failed.", status.GetProperty("lastLaunch").GetString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_game_is_ours_when_its_plugins_fail(bool listed)
    {
        _special = r => r.Method != Methods.PluginsList ? null
            : listed ? JsonRpcResponse.Ok(r.Id, new[] { new PluginInfo { Path = "bad.dll", Loaded = false, Error = "ctor threw" } })
            : JsonRpcResponse.Fail(r.Id, ErrorCodes.InternalError, "no list");

        Exception error = await Assert.ThrowsAnyAsync<Exception>(() => Launch());

        Assert.Contains(listed ? "ctor threw" : "no list", error.Message);
        Assert.True(_game.StartedHere(_endpoint));
        await _game.CloseAsync(default);
        Assert.Equal(1, _process.Closed);
    }

    [Fact]
    public async Task The_game_is_ours_when_its_world_does_not_load()
    {
        _world = new WorldStateResult { State = "menu" };
        Assert.Contains("did not finish loading", (await Refused(() => Launch(TimeSpan.FromSeconds(3)))).Message);
        Assert.True(_game.StartedHere(_endpoint));
        Assert.False(_game.Launching);
    }

    [Fact]
    public async Task Building_does_not_count_as_waiting()
    {
        Hold();
        Task launch = Launch(TimeSpan.FromSeconds(3));
        await Until(() => Runs.Length == 1);
        await Task.Delay(3500);
        Assert.False(launch.IsCompleted);
        File.Delete(PathOf("hold"));
        await launch;
    }

    [Fact]
    public async Task The_world_is_looked_at_once_when_the_time_is_up()
    {
        using var client = new Se2Client(_endpoint);
        await GameLauncher.WaitForWorldAsync(client, DateTime.UtcNow.AddMinutes(-1));
        _world = new WorldStateResult { State = "loading" };
        await Assert.ThrowsAsync<TimeoutException>(() => GameLauncher.WaitForWorldAsync(client, DateTime.UtcNow.AddMinutes(-1)));
    }

    // ---- close ----

    [Fact]
    public async Task Closing_unloads_first_and_kills_only_a_stuck_game_of_the_agents()
    {
        await Launch();
        _process.ExitsByItself = false;
        await _game.CloseAsync(default);
        Assert.Contains(_agent.Seen, s => s.Method == Methods.WorldUnload && s.Params.Contains("false"));
        Assert.Equal((1, 1), (_process.Closed, _process.Killed));
    }

    [Fact]
    public async Task A_game_with_the_users_own_world_is_not_closed()
    {
        await Launch();
        _world = new WorldStateResult { State = "loaded", LoadedByAgent = false };
        Assert.Contains("world of their own", (await Refused(() => _game.CloseAsync(default))).Message);
        Assert.DoesNotContain(_agent.Seen, s => s.Method == Methods.WorldUnload);
        Assert.Equal((0, 0), (_process.Closed, _process.Killed));
    }

    [Fact]
    public async Task A_refused_unload_stops_the_closing()
    {
        await Launch();
        _special = r => r.Method == Methods.WorldUnload ? JsonRpcResponse.Fail(r.Id, ErrorCodes.InvalidParams, "(it is the player's own). pass force") : null;
        Assert.Contains("world of their own", (await Refused(() => _game.CloseAsync(default))).Message);
        Assert.Equal((0, 0), (_process.Closed, _process.Killed));
    }

    [Fact]
    public async Task A_world_state_that_fails_stops_the_closing()
    {
        await Launch();
        _special = r => r.Method == Methods.WorldState ? JsonRpcResponse.Fail(r.Id, ErrorCodes.InternalError, "broken") : null;
        Assert.Contains("Can't tell whose world is open", (await Refused(() => _game.CloseAsync(default))).Message);
        Assert.Equal((0, 0), (_process.Closed, _process.Killed));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_game_whose_agent_is_gone_is_closed_but_never_killed(bool exits)
    {
        await Launch();
        _process.ExitsByItself = exits;
        // The same game, but nothing listens.
        EndpointFile.Write(_endpoint with { Port = ClientTests.FreePort() }, PathOf("agent.json"));
        if (exits)
            await _game.CloseAsync(default);
        else
            Assert.Contains("was not killed", (await Refused(() => _game.CloseAsync(default))).Message);
        Assert.Equal((1, 0), (_process.Closed, _process.Killed));
    }

    [Fact]
    public async Task A_caller_with_a_throwaway_world_may_kill_a_game_that_hangs()
    {
        using var client = new Se2Client(_endpoint with { Port = ClientTests.FreePort() });
        _process.ExitsByItself = false;
        Assert.Equal(CloseResult.Closed, await GameProcess.CloseAsync(client, _process, throwawayWorld: true, TimeSpan.FromMilliseconds(50)));
        Assert.Equal(1, _process.Killed);
    }

    // ---- the client ----

    [Fact]
    public async Task A_long_step_gets_the_time_the_agent_takes()
    {
        // The agent allows 10 s and a tenth of a second per tick.
        foreach (int frames in new[] { 1, 600, SimStepParams.MaxFrames })
            Assert.True(Se2Client.StepTimeout(frames) > TimeSpan.FromSeconds(10 + frames / 10.0));

        // And the call uses it instead of the client's own limit.
        _special = r =>
        {
            Thread.Sleep(1000);
            return JsonRpcResponse.Ok(r.Id, new SimState { Paused = true });
        };
        using var client = new Se2Client(_endpoint, timeout: TimeSpan.FromMilliseconds(100));
        Assert.True((await client.StepAsync(SimStepParams.MaxFrames)).Paused);
    }
}

public class BootWorldTests
{
    [Theory]
    [InlineData("Key 1", true, "-noAutosave", "-start:Key 1")]
    [InlineData("KEY 1", true, "-noAutosave", "-start:Key 1")]
    [InlineData("$Content:EmptyWorld", true, "-noAutosave", "-startContent:EmptyWorld")]
    [InlineData("My Own", false, "-noAutosave", "-start:Typo")]
    [InlineData("EmptyWorld", false, "-noAutosave", "-startContent:EmptyWorld")] // a save with the scenario's name
    [InlineData("Key 1", false, "-start:Key 1")] // not from this framework
    [InlineData("Key 1", false, "-noAutosave")]
    [InlineData("Key 1", false, "-noAutosave", "-start:Key 1", "-startLast")]
    [InlineData(null, false, "-noAutosave", "-start:Key 1")]
    public void Only_the_world_the_game_was_started_into_is_the_agents(string? loaded, bool expected, params string[] argv) =>
        Assert.Equal(expected, BootWorld.Is(["SpaceEngineers2.exe", "-plugins:a.dll", .. argv], loaded));
}
