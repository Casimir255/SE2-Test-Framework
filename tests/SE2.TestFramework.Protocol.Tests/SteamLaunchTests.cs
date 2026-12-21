using SE2.TestFramework.Client;
using SE2.TestFramework.Loader;
using SE2.TestFramework.Mcp;
using Xunit;

namespace SE2.TestFramework.Protocol.Tests;

/// <summary>Launching with a stand-in run-game.ps1, Steam, loader and agent.</summary>
public sealed class SteamLaunchTests : LoaderFolder
{
    private sealed class Clock(Func<DateTimeOffset> now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now();
    }

    private readonly FakeAgent _agent = new();
    /// <summary>Taken once: each one the fake gives has another start time.</summary>
    private readonly EndpointInfo _endpoint;
    private readonly List<string> _urls = [], _log = [];
    private readonly string _agentDir, _endpointFile;
    private volatile WorldStateResult _world = new() { State = "loaded", LoadedByAgent = true };
    private volatile bool _running;
    private Action? _steam;

    public SteamLaunchTests()
    {
        _endpoint = _agent.Endpoint;
        _agentDir = Directory.CreateDirectory(Path.Combine(Dir, "src", "SE2.TestFramework.Agent")).FullName;
        _endpointFile = Path.Combine(Dir, "agent.json");
        File.WriteAllText(Path.Combine(_agentDir, "run-game.ps1"), """
            param([switch]$NoBuild, [switch]$NoLaunch, [string]$World, [string]$Scenario, [string]$Plugins, [string]$ModDirs, [switch]$CrashReports, [switch]$DeployOnly)
            Add-Content (Join-Path $PSScriptRoot "runs.txt") "DeployOnly=$DeployOnly Scenario=$Scenario"
            New-Item -ItemType Directory -Force (Join-Path $PSScriptRoot "bin\Deploy") | Out-Null
            Set-Content (Join-Path $PSScriptRoot "bin\Deploy\SE2.TestFramework.Agent.dll") "agent"
            """);
        _agent.Respond = r => r.Method switch
        {
            Methods.WorldState => JsonRpcResponse.Ok(r.Id, _world),
            Methods.PlayerGet => JsonRpcResponse.Ok(r.Id, new PlayerInfo { Character = new EntityInfo { Id = "1:1" } }),
            _ => null,
        };
        File.WriteAllText(Files.LoaderDll, "loader");
    }

    public override void Dispose()
    {
        _agent.Dispose();
        base.Dispose();
    }

    private string Runs => File.ReadAllText(Path.Combine(_agentDir, "runs.txt")).Trim();

    private SteamWay Way => new()
    {
        Files = Files,
        OpenUrl = url => { _urls.Add(url); _steam?.Invoke(); },
        IsGameRunning = () => _running,
        Clock = new Clock(() => Now),
        Poll = TimeSpan.FromMilliseconds(10),
    };

    private LaunchOptions Options => new() { AgentDir = _agentDir, Scenario = "EmptyWorld", EndpointFile = _endpointFile, Steam = Way };

    private Task<SteamStart?> Start(LaunchOptions? options = null) => GameLauncher.StartAsync(options ?? Options, _log.Add);

    private LaunchRequest Take() => LaunchRequest.Claim(Files, () => Now).Request!;

    /// <summary>The loader in a game that Steam started: answers for the process the fake agent claims to be.</summary>
    private LaunchRequest Answer(string state = LaunchStates.Accepted, string? message = null)
    {
        LaunchRequest r = Take();
        new LaunchResult { Nonce = r.Nonce, State = state, Message = message, Pid = _endpoint.Pid }.Write(Files);
        return r;
    }

    private void ComeUp()
    {
        Answer();
        EndpointFile.Write(_endpoint, _endpointFile);
    }

    // ---- which way ----

    [Fact]
    public async Task With_the_loader_Steam_starts_the_game_without_arguments()
    {
        LaunchRequest? got = null;
        _steam = () =>
        {
            got = Answer();
            EndpointFile.Write(_endpoint, _endpointFile);
        };
        string plugin = Dll("Mine.dll");
        SteamStart start = (await Start(Options with { Plugins = [plugin] }))!;
        Assert.Equal(["steam://rungameid/1133870"], _urls);
        Assert.Equal("DeployOnly=True Scenario=", Runs);
        Assert.Equal(("EmptyWorld", false, Environment.ProcessId), (got!.Scenario, got.CrashReports, got.OwnerPid));
        Assert.Equal(Path.Combine(_agentDir, "bin", "Deploy", "SE2.TestFramework.Agent.dll"), got.Agent);
        Assert.Equal([plugin], got.Plugins);

        using Se2Client client = await GameLauncher.WaitForAgentAsync(null, _endpointFile, TimeSpan.FromSeconds(20), steam: start);
        await GameLauncher.WaitForWorldAsync(client, DateTime.UtcNow.AddSeconds(5));
    }

    [Fact]
    public async Task Without_the_loader_it_says_so_and_starts_directly()
    {
        File.Delete(Files.LoaderDll);
        Assert.Null(await Start());
        Assert.Contains(_log, l => l.Contains("se2test setup"));
        Assert.Equal("DeployOnly=False Scenario=EmptyWorld", Runs);
        Assert.Empty(_urls);
        Assert.False(File.Exists(Files.Request));
    }

    [Fact]
    public async Task Direct_is_direct_and_says_nothing()
    {
        Assert.Null(await Start(Options with { Direct = true }));
        Assert.Equal("DeployOnly=False Scenario=EmptyWorld", Runs);
        Assert.Empty(_urls);
        Assert.DoesNotContain(_log, l => l.Contains("setup"));
    }

    [Fact]
    public void A_launch_the_loader_would_refuse_is_direct()
    {
        Assert.Contains("not a full path", SteamStart.WhyNot(Way, Options with { Plugins = [@"\\server\share\a.dll"] }));
        Assert.Null(SteamStart.WhyNot(Way, Options));
        Assert.Equal("", SteamStart.WhyNot(Way, Options with { Direct = true }));
    }

    [Fact]
    public async Task A_missing_plugin_is_noticed_before_the_build()
    {
        string gone = Path.Combine(Dir, "gone.dll");
        // Either way: the direct one checks it too.
        await Assert.ThrowsAsync<FileNotFoundException>(() => Start(Options with { Plugins = [gone] }));
        Assert.Throws<FileNotFoundException>(() => GameLauncher.BuildArguments("run.ps1", Options with { Plugins = [gone] }, deployOnly: true));
        Assert.Empty(_urls);
    }

    [Fact]
    public async Task A_game_with_mods_starts_without_a_world()
    {
        await Start(Options with { Scenario = null, ModSearchDirs = [Dir] });
        LaunchRequest r = Take();
        Assert.Equal([Dir], r.ModDirs);
        Assert.Null(r.Scenario ?? r.World);
    }

    [Fact]
    public async Task A_running_game_is_left_alone()
    {
        _running = true;
        Assert.Contains("is running", (await Assert.ThrowsAsync<LaunchException>(() => Start())).Message);
        Assert.Empty(_urls);
        Assert.False(File.Exists(Files.Request));
    }

    [Fact]
    public async Task Without_Steam_the_request_is_taken_back()
    {
        _steam = () => throw new System.ComponentModel.Win32Exception("no application");
        Assert.Contains("--direct", (await Assert.ThrowsAsync<LaunchException>(() => Start())).Message);
        Assert.False(File.Exists(Files.Request));
    }

    // ---- waiting ----

    [Fact]
    public async Task A_loader_that_never_answers_means_the_line_is_missing()
    {
        SteamStart start = (await Start())!;
        Assert.False(start.Look());
        _running = true;
        Now = Now.AddSeconds(30);
        Assert.False(start.Look());
        Now = Now.AddSeconds(44);
        Assert.False(start.Look());
        Now = Now.AddSeconds(1);
        string message = Assert.Throws<LaunchException>(() => start.Look()).Message;
        Assert.Contains("Launch Options", message);
        Assert.Contains(Files.LaunchOptionsLine, message);
        Assert.False(File.Exists(Files.Request));
    }

    [Fact]
    public async Task A_first_copy_that_exits_does_not_count_as_a_silent_loader()
    {
        SteamStart start = (await Start())!;
        _running = true;
        Assert.False(start.Look());
        Now = Now.AddSeconds(40);
        _running = false;
        Assert.False(start.Look());
        _running = true;
        Now = Now.AddSeconds(10);
        Assert.False(start.Look());
        Answer();
        Assert.True(start.Look());
    }

    [Fact]
    public async Task A_loader_that_can_not_see_Steam_says_that()
    {
        SteamStart start = (await Start())!;
        LoaderRun.Start(Files, null!, [], _ => null, () => Now);
        _running = true;
        Assert.False(start.Look());
        Now = Now.AddSeconds(45);
        Assert.Contains("Steam did not start this copy", Assert.Throws<LaunchException>(() => start.Look()).Message);
    }

    [Fact]
    public async Task When_Steam_takes_too_long_the_request_is_withdrawn()
    {
        SteamStart start = (await Start())!;
        Now = Now.AddSeconds(119);
        Assert.False(start.Look());
        Now = Now.AddSeconds(1);
        Assert.Contains("starts normally", Assert.Throws<LaunchException>(() => start.Look()).Message);
        Assert.False(File.Exists(Files.Request));
    }

    [Fact]
    public async Task A_request_taken_at_the_last_moment_is_still_waited_for()
    {
        SteamStart start = (await Start())!;
        LaunchRequest r = Take();
        Now = Now.AddMinutes(3);
        Assert.False(start.Look());
        new LaunchResult { Nonce = r.Nonce, State = LaunchStates.Accepted, Pid = 7 }.Write(Files);
        Assert.True(start.Look());
        Assert.Equal(7, start.Pid);
    }

    [Fact]
    public async Task A_launch_nobody_waits_for_is_taken_back()
    {
        SteamStart start = (await Start())!;
        using var stop = new CancellationTokenSource(200);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start.WaitForLoaderAsync(TimeSpan.FromMinutes(1), stop.Token));
        Assert.False(File.Exists(Files.Request));
    }

    [Fact]
    public async Task A_refusal_says_why()
    {
        SteamStart start = (await Start())!;
        Answer(LaunchStates.Refused, "The agent did not load: bad.");
        Assert.Contains("did not load: bad.", (await Assert.ThrowsAsync<LaunchException>(() => start.WaitForLoaderAsync(TimeSpan.FromSeconds(5)))).Message);
    }

    [Fact]
    public async Task A_missing_autosave_guard_stops_the_launch_but_the_game_is_ours()
    {
        _world = new WorldStateResult { StartProblem = "The agent can't keep its worlds from autosaving in this game build (gone)." };
        _steam = ComeUp;
        SteamStart start = (await Start())!;
        EndpointInfo? ours = null;
        Assert.Contains("autosaving", (await Assert.ThrowsAsync<LaunchException>(() =>
            GameLauncher.WaitForAgentAsync(null, _endpointFile, TimeSpan.FromSeconds(20), answered: e => ours = e, steam: start))).Message);
        Assert.NotNull(ours);
    }

    [Fact]
    public async Task An_agent_in_another_process_is_not_the_one_that_was_started()
    {
        _steam = () =>
        {
            Answer();
            EndpointFile.Write(_endpoint with { Pid = _endpoint.Pid + 1 }, _endpointFile);
        };
        SteamStart start = (await Start())!;
        await Assert.ThrowsAsync<TimeoutException>(() => GameLauncher.WaitForAgentAsync(null, _endpointFile, TimeSpan.FromSeconds(3), steam: start));
    }

    [Fact]
    public async Task A_world_that_did_not_load_ends_the_wait()
    {
        _world = new WorldStateResult { State = "menu", StartProblem = "The world was not loaded: bad definition" };
        using var client = new Se2Client(_endpoint);
        Assert.Contains("bad definition", (await Assert.ThrowsAsync<LaunchException>(() => GameLauncher.WaitForWorldAsync(client, DateTime.UtcNow.AddMinutes(1)))).Message);
    }

    [Fact]
    public async Task A_launch_that_timed_out_is_taken_back()
    {
        SteamStart start = (await Start())!;
        Assert.Contains("starts normally", (await Assert.ThrowsAsync<TimeoutException>(() => start.WaitForLoaderAsync(TimeSpan.FromMilliseconds(100)))).Message);
        Assert.False(File.Exists(Files.Request));
    }

    [Fact]
    public async Task A_waiting_launch_is_not_replaced()
    {
        await Start();
        string first = File.ReadAllText(Files.Request);
        Assert.Contains("another launch", (await Assert.ThrowsAsync<LaunchException>(() => Start())).Message);
        Assert.Equal(first, File.ReadAllText(Files.Request));
        Assert.Single(_urls);

        // Nobody can use it any more.
        Now = Now.AddMinutes(3);
        Assert.NotNull(await Start());
    }

    [Fact]
    public async Task A_request_nobody_waits_for_is_replaced()
    {
        (LaunchRequest.Create(Now) with { OwnerStartedAt = Now.AddYears(-1) }).Write(Files);
        using SteamStart start = (await Start())!;
        Assert.Equal("EmptyWorld", Take().Scenario);
    }

    [Fact]
    public async Task A_disposed_launch_is_taken_back()
    {
        (await Start())!.Dispose();
        Assert.False(File.Exists(Files.Request));
    }

    [Fact]
    public async Task While_the_server_still_watches_the_request_stays_after_the_timeout()
    {
        SteamStart start = (await Start())!;
        start.KeepAfterTimeout = true;
        await Assert.ThrowsAsync<TimeoutException>(() => start.WaitForLoaderAsync(TimeSpan.FromMilliseconds(100)));
        Assert.True(File.Exists(Files.Request));
    }

    [Fact]
    public async Task An_outdated_loader_is_mentioned()
    {
        string source = Path.Combine(Directory.CreateDirectory(LoaderSetup.ProjectDir(_agentDir)).FullName, "LoaderPlugin.cs");
        File.WriteAllText(source, "");
        File.SetLastWriteTimeUtc(source, DateTime.UtcNow.AddDays(-1));
        (await Start())!.Dispose();
        Assert.DoesNotContain(_log, l => l.Contains("older"));
        File.SetLastWriteTimeUtc(source, DateTime.UtcNow.AddDays(1));
        (await Start())!.Dispose();
        Assert.Single(_log, l => l.Contains("older") && l.Contains("se2test setup"));
    }

    [Fact]
    public async Task A_direct_launch_leaves_no_request_for_the_loader()
    {
        await Start();
        Assert.Null(await Start(Options with { Direct = true }));
        Assert.False(File.Exists(Files.Request));
    }

    [Fact]
    public async Task A_request_of_another_launch_ends_the_wait()
    {
        SteamStart start = (await Start())!;
        Take();
        File.WriteAllText(Files.Request, $"{{\"nonce\":\"{Guid.NewGuid():N}\"}}");
        Assert.Contains("Another launch replaced", Assert.Throws<LaunchException>(() => start.Look()).Message);
        Assert.True(File.Exists(Files.Request));
    }

    [Fact]
    public async Task A_game_that_closes_while_it_loads_the_plugins_ends_the_wait()
    {
        SteamStart start = (await Start())!;
        _running = true;
        Take();
        Assert.False(start.Look());
        _running = false;
        Now = Now.AddSeconds(1);
        Assert.False(start.Look());
        Now = Now.AddSeconds(5);
        string message = Assert.Throws<LaunchException>(() => start.Look()).Message;
        Assert.Contains("closed while loading plugins", message);
        Assert.Contains(Files.LoaderLog, message);
    }

    [Fact]
    public async Task A_loader_that_took_the_request_and_went_silent_is_not_called_missing()
    {
        SteamStart start = (await Start())!;
        _running = true;
        Take();
        Assert.False(start.Look());
        Now = Now.AddSeconds(44);
        Assert.False(start.Look());
        Now = Now.AddSeconds(1);
        string message = Assert.Throws<LaunchException>(() => start.Look()).Message;
        Assert.Contains("took the request", message);
        Assert.DoesNotContain("Launch Options", message);
    }

    [Fact]
    public void An_agent_on_a_network_folder_is_started_directly() =>
        Assert.Contains("not a full path", SteamStart.WhyNot(Way, Options with { AgentDir = @"\\server\share\src\SE2.TestFramework.Agent" }));

    // ---- MCP server ----

    private GameSession Session()
    {
        string game = Directory.CreateDirectory(Path.Combine(Dir, "SE2", "Game2")).FullName;
        File.WriteAllText(Path.Combine(game, "Game2.Simulation.dll"), "");
        Directory.CreateDirectory(Path.Combine(Dir, "SE2", "GameData", "Vanilla", "Worlds", "EmptyWorld"));
        File.WriteAllText(Path.Combine(_agentDir, "Game2Dir.local.props"), $"<Project><PropertyGroup><Game2Dir>{game}</Game2Dir></PropertyGroup></Project>");
        return new GameSession(_endpointFile)
        {
            Steam = Way,
            AgentDir = _agentDir,
            IsGameRunning = () => _running,
            FindGame = _ => new FakeGame(),
            ClosePatience = TimeSpan.FromMilliseconds(200),
        };
    }

    private static Task Launch(GameSession session, double seconds) => session.LaunchAsync(null, null, null, TimeSpan.FromSeconds(seconds), default);

    [Fact]
    public async Task The_server_owns_a_game_it_started_through_Steam()
    {
        _steam = ComeUp;
        GameSession session = Session();
        await Launch(session, 30);
        Assert.Single(_urls);
        Assert.True(session.StartedHere(_endpoint));
        await session.CloseAsync(default);
    }

    [Fact]
    public async Task A_late_loader_still_makes_the_game_the_servers()
    {
        GameSession session = Session();
        await Assert.ThrowsAsync<ToolException>(() => Launch(session, 1));
        Assert.True(session.Launching);
        ComeUp();
        await Until(() => session.StartedHere(_endpoint) && !session.Launching);
        Assert.Null(session.LaunchProblem);
    }

    [Fact]
    public async Task A_late_refusal_is_reported_and_the_game_stays_the_players()
    {
        GameSession session = Session();
        await Assert.ThrowsAsync<ToolException>(() => Launch(session, 1));
        Answer(LaunchStates.Refused, "The request has expired.");
        await Until(() => !session.Launching);
        Assert.Contains("expired", session.LaunchProblem);
        Assert.False(session.StartedHere(_endpoint));
    }

    private static async Task Until(Func<bool> done)
    {
        DateTime end = DateTime.UtcNow.AddSeconds(30);
        while (!done())
        {
            Assert.True(DateTime.UtcNow < end, "It did not happen in time.");
            await Task.Delay(50);
        }
    }
}
