using SE2.TestFramework.Client;
using SE2.TestFramework.Mods;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Mcp;

/// <summary>The way to the game: where its agent listens, whether this server started it, and whose world is open.</summary>
internal sealed class GameSession(string? endpointFile)
{
    public const string DefaultScenario = "EmptyWorld";

    /// <summary>--allow-own-world: tools may change a world the user opened.</summary>
    public bool AllowOwnWorld { get; init; }

    // Tests replace these, so they never look at or touch a real game.
    internal Func<bool> IsGameRunning { get; init; } = GameProcess.IsRunning;
    internal Func<EndpointInfo, IClosable?> FindGame { get; init; } = GameProcess.FindClosable;
    internal TimeSpan ClosePatience { get; init; } = TimeSpan.FromSeconds(60);
    /// <summary>Null: the real Steam, and the loader if it is set up.</summary>
    internal SteamWay? Steam { get; init; }
    /// <summary>Null: looked for at each launch.</summary>
    internal string? AgentDir { get; init; }
    internal string ModIndex { get; init; } = ModLaunch.DefaultModIndex;
    internal string SavesDir { get; init; } = SaveScanner.DefaultSavesDir;
    /// <summary>How long a game whose agent did not answer in time still counts as started here when it does.</summary>
    internal TimeSpan LateWatch { get; init; } = TimeSpan.FromMinutes(10);

    private readonly object _gate = new();
    /// <summary>The launch that is going on.</summary>
    private Launch? _launch;
    /// <summary>The game this server started, once its agent answered.</summary>
    private volatile EndpointInfo? _started;
    private volatile string? _launchProblem;
    private volatile IReadOnlyList<string> _launchWarnings = [];

    private sealed class Launch
    {
        public readonly TaskCompletionSource Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>Set once the launch was given up on, and only its agent is still watched for.</summary>
        public volatile bool Late;
        public readonly CancellationTokenSource StopWatching = new();
    }

    public bool Launching
    {
        get { lock (_gate) return _launch != null; }
    }

    /// <summary>Why the last launch failed. Its call may have been cancelled before it could say so.</summary>
    public string? LaunchProblem => _launchProblem;

    /// <summary>What the person should know about the mods of the last launch, for example that one is not built again. Null: nothing.</summary>
    public IReadOnlyList<string>? LaunchWarnings => _launchWarnings is { Count: > 0 } w ? w : null;

    /// <summary>A client for one tool call. Reads the endpoint file each time: a restarted game has a new port and token.</summary>
    public Se2Client Connect() => TryConnect() ?? throw new ToolException(NotConnected);

    /// <summary>Null when no agent runs.</summary>
    public Se2Client? TryConnect()
    {
        try { return Se2Client.FromEndpointFile(endpointFile); }
        catch (Se2RpcException) { return null; }
    }

    public string NotConnected =>
        Launching ? "The game is launching: building the agent, waiting for Steam (which may ask the user to accept the start), or loading. Check game_status in a while."
        : IsGameRunning() ? "Space Engineers 2 is running, but without the agent, or it is still starting. If this lasts, the user has to close it before game_launch."
        : "The game is not running. Ask the user before starting it with game_launch.";

    public bool StartedHere(EndpointInfo endpoint) => _started is { } s && Same(s, endpoint);

    private static bool Same(EndpointInfo a, EndpointInfo b) => a.Pid == b.Pid && a.StartedAt == b.StartedAt;

    /// <summary>
    /// What to start. There is always a world to boot into: run-game.ps1 then passes -noAutosave, so the game doesn't
    /// save the world by itself. Crash reports stay off.
    /// </summary>
    public static LaunchOptions Options(string[]? plugins, string? scenario, string? world, string? endpointFile = null)
    {
        scenario = Blank(scenario);
        world = Blank(world);
        if (scenario != null && world != null)
            throw new ToolException("Give a scenario or a world, not both.");
        foreach (string? name in new[] { scenario, world })
            // These end up on the game's command line.
            if (name != null && (name.StartsWith('-') || name.Contains('"') || name.EndsWith('\\')))
                throw new ToolException($"'{name}' is not a world's name.");
        foreach (string plugin in plugins ?? [])
            if (!Path.IsPathFullyQualified(plugin))
                throw new ToolException($"'{plugin}' is not a full path.");
        return new LaunchOptions
        {
            Plugins = [.. plugins ?? []],
            Scenario = world == null ? scenario ?? DefaultScenario : null,
            World = world,
            EndpointFile = endpointFile,
        };

        static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    /// <summary>
    /// The key of the world on disk. The game goes to its menu without a word when there is no such world, and the next
    /// one the user opens there is theirs.
    /// </summary>
    private async Task<LaunchOptions> ResolveWorldAsync(LaunchOptions options)
    {
        if (options.World != null)
            return options with { World = Find(SaveScanner.ListSaves(SavesDir), options.World, "save") };
        string gameDir = await GameLauncher.FindGameDirAsync(options.AgentDir!)
            ?? throw new ToolException("Cannot find Space Engineers 2. The user has to install it from Steam, or run tools\\find-game.ps1 in the agent project.");
        return options with { Scenario = Find(SaveScanner.ListScenarios(SaveScanner.DefaultScenariosDir(gameDir)), options.Scenario!, "scenario") };
    }

    private static string Find(List<WorldInfo> worlds, string wanted, string kind)
    {
        if (SaveScanner.Find(worlds, wanted) is { } world)
            return world.Key;
        var closest = worlds.OrderBy(w => Math.Min(Distance(w.Key, wanted), Distance(w.Name, wanted))).Take(5)
            .Select(w => w.Name == w.Key ? w.Key : $"{w.Key} ({w.Name})").ToList();
        throw new ToolException($"There is no {kind} '{wanted}'. {(closest.Count == 0 ? $"No {kind}s were found." : $"Closest: {string.Join(", ", closest)}.")}");
    }

    /// <summary>Edits from one to the other. A name that contains the other comes first.</summary>
    private static int Distance(string a, string b)
    {
        a = a.ToLowerInvariant();
        b = b.ToLowerInvariant();
        if (a.Contains(b) || b.Contains(a))
            return 0;
        int[] row = [.. Enumerable.Range(0, b.Length + 1)];
        for (int i = 1; i <= a.Length; i++)
        {
            int diagonal = row[0];
            row[0] = i;
            for (int j = 1; j <= b.Length; j++)
                (diagonal, row[j]) = (row[j], Math.Min(Math.Min(row[j], row[j - 1]) + 1, diagonal + (a[i - 1] == b[j - 1] ? 0 : 1)));
        }
        return row[^1];
    }

    /// <summary>
    /// Starts the game and waits until its world is loaded. <paramref name="ct"/> only ends the waiting: a client that
    /// gives up on the call must not leave a game behind that nobody started.
    /// </summary>
    public async Task LaunchAsync(string[]? plugins, string? scenario, string? world, TimeSpan timeout, CancellationToken ct,
        string[]? mods = null, bool skipLint = false, bool direct = false)
    {
        LaunchOptions options = Options(plugins, scenario, world, endpointFile);
        if (mods?.FirstOrDefault(m => !Path.IsPathFullyQualified(m)) is { } relative)
            throw new ToolException($"'{relative}' is not a full path.");
        options = options with { AgentDir = AgentDir ?? GameLauncher.FindAgentDir(), Direct = direct, Steam = Steam };
        var launch = new Launch();
        lock (_gate)
        {
            // A late one is only watched for. If its game never came up, starting again is right.
            if (_launch is { } other && (!other.Late || IsGameRunning()))
                throw new ToolException("A launch is already going on. Wait for it: game_status shows when it is done.");
            using (Se2Client? running = TryConnect())
                if (running != null || IsGameRunning())
                    throw new ToolException(running != null && StartedHere(running.Endpoint)
                        ? "The game already runs. To start it again, for example with other plugins, use game_close first."
                        : "The game already runs, and this server did not start it. The user has to close it before game_launch.");
            if (options.AgentDir == null)
                throw new ToolException($"Cannot find the agent project. Its folder, src\\SE2.TestFramework.Agent, has to be in {GameLauncher.AgentDirVariable} in this server's environment.");
            _launch?.StopWatching.Cancel();
            _launch = launch;
            _launchProblem = null;
            _launchWarnings = [];
        }
        _ = Task.Run(() => RunAsync(launch, options, timeout, mods ?? [], skipLint), CancellationToken.None);
        await launch.Result.Task.WaitAsync(ct);
    }

    /// <summary>The whole launch. Belongs to the server, not to a call.</summary>
    private async Task RunAsync(Launch launch, LaunchOptions options, TimeSpan timeout, string[] mods, bool skipLint)
    {
        try
        {
            options = await ResolveWorldAsync(options);
            EndpointInfo? old = EndpointFile.TryRead(endpointFile);
            ModLaunch? withMods = mods.Length > 0 ? ModLaunch.Prepare(mods, skipLint, GameFolder.Find(), ModIndex) : null;
            _launchWarnings = withMods?.Warnings ?? [];
            using SteamStart? steam = await GameLauncher.StartAsync(withMods?.Options(options) ?? options, Console.Error.WriteLine);
            // It is watched for longer, see WatchLateAsync.
            if (steam != null)
                steam.KeepAfterTimeout = true;
            // Building the agent doesn't count.
            DateTime deadline = DateTime.UtcNow + timeout;
            Se2Client client;
            try
            {
                client = await GameLauncher.WaitForAgentAsync(old, endpointFile, timeout, answered: Own, steam: steam);
            }
            catch (PluginLoadException ex)
            {
                throw new ToolException($"The game started, but a plugin did not load. {ex.Message}. Use game_close, fix the plugin and launch again.");
            }
            catch (TimeoutException ex)
            {
                launch.Late = true;
                Fail(launch, new ToolException($"{ex.Message} If the game still comes up in the next {LateWatch.TotalMinutes:0} minutes, game_status shows it and game_close can close it.{(withMods == null ? "" : " Its world with the mods is loaded then too.")}"));
                await WatchLateAsync(launch, old, withMods, options, timeout, steam);
                return;
            }
            using (client)
            {
                try
                {
                    if (withMods != null)
                        await withMods.LoadWorldAsync(client, options.Scenario, options.World, deadline);
                    else
                        await GameLauncher.WaitForWorldAsync(client, deadline);
                }
                catch (TimeoutException ex) { throw new ToolException(withMods == null ? "The game started, but its world did not finish loading in time. Check game_status in a while." : HowToLoad(withMods, options, ex)); }
            }
            Done(launch);
            launch.Result.TrySetResult();
        }
        catch (Exception ex) { Fail(launch, ex); }
        finally { Done(launch); }
    }

    private void Own(EndpointInfo endpoint)
    {
        _started = endpoint;
        _launchProblem = null;
    }

    /// <summary>
    /// Steam's prompt may be accepted much later. The game is still the one started here then. With mods it started into its
    /// menu, so their world is loaded here.
    /// </summary>
    private async Task WatchLateAsync(Launch launch, EndpointInfo? old, ModLaunch? withMods, LaunchOptions options, TimeSpan timeout, SteamStart? steam)
    {
        CancellationToken stop = launch.StopWatching.Token;
        Se2Client client;
        try { client = await GameLauncher.WaitForAgentAsync(old, endpointFile, LateWatch, stop, Own, steam); }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or PluginLoadException or Se2RpcException or LaunchException)
        {
            if (ex is PluginLoadException or LaunchException)
                Late(ex.Message);
            return;
        }
        using (client)
        {
            if (withMods == null)
            {
                // Started with arguments the game loads its world itself, and has nothing to say about it.
                if (steam == null)
                    return;
                try { await GameLauncher.WaitForWorldAsync(client, DateTime.UtcNow + timeout, stop); }
                catch (OperationCanceledException) { }
                catch (Exception ex) when (ex is TimeoutException or Se2RpcException or LaunchException)
                {
                    if (StartedHere(client.Endpoint))
                        Late(CallFilter.Describe("game_launch", ex));
                }
                return;
            }
            try { await withMods.LoadWorldAsync(client, options.Scenario, options.World, DateTime.UtcNow + timeout, stop); }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is TimeoutException or Se2RpcException)
            {
                // Not when it was closed meanwhile.
                if (StartedHere(client.Endpoint))
                    Late(HowToLoad(withMods, options, ex));
            }
        }

        void Late(string problem)
        {
            _launchProblem = problem;
            Console.Error.WriteLine($"game_launch: {problem}");
        }
    }

    private static string HowToLoad(ModLaunch withMods, LaunchOptions options, Exception ex) =>
        $"The game started, but not the world with the mods. {CallFilter.Describe("game_launch", ex).TrimEnd('.')}. Check game_status in a while. If it stays in the menu, use world_load with "
        + (options.World != null ? $"save \"{options.World}\"" : $"scenario \"{options.Scenario}\"") + $" and mods {string.Join(", ", withMods.Mods.Select(m => $"\"{m}\""))}.";

    private void Fail(Launch launch, Exception ex)
    {
        _launchProblem = CallFilter.Describe("game_launch", ex);
        Console.Error.WriteLine($"game_launch: {_launchProblem}");
        // Before the answer, or a call right after it would still find this launch going on.
        if (!launch.Late)
            Done(launch);
        launch.Result.TrySetException(ex);
        _ = launch.Result.Task.Exception; // Nobody may be waiting any more.
    }

    private void Done(Launch launch)
    {
        lock (_gate)
            if (_launch == launch)
                _launch = null;
    }

    /// <summary>Closes the game without saving, only if this server started it.</summary>
    public async Task CloseAsync(CancellationToken ct)
    {
        using Se2Client client = Connect();
        if (!StartedHere(client.Endpoint))
            throw new ToolException("This server did not start the running game, so it doesn't close it. The user has to do that.");
        WorldStateResult? world = null;
        try { world = await client.GetWorldStateAsync(ct); }
        // It hangs or is on its way out: closing it is still right. Any other error says nothing about the world.
        catch (Se2RpcException ex) when (ex.Code == ErrorCodes.EngineTimeout || ex.IsUnreachable) { }
        catch (Se2RpcException ex)
        {
            throw new ToolException($"Can't tell whose world is open, so the game is not closed: {CallFilter.Describe("game_close", ex)}");
        }
        if (world is { State: "loaded", LoadedByAgent: false })
            throw new ToolException(OwnWorldOpen);
        switch (await GameProcess.CloseAsync(client, FindGame(client.Endpoint), throwawayWorld: false, ClosePatience))
        {
            case CloseResult.PlayersWorld:
                throw new ToolException(OwnWorldOpen);
            case CloseResult.StillRunning:
                throw new ToolException("The game does not close, and its agent does not say whether the user has a world of their own open, so it was not killed. The user has to close it.");
            case CloseResult.NotRunning:
                throw new ToolException("The game was not running any more.");
        }
        _started = null;
    }

    private const string OwnWorldOpen = "The user opened a world of their own in this game, and closing would lose unsaved progress. The user has to close it.";

    /// <summary>Refuses a tool that changes the game while the user has their own world open, or when that is unknown.</summary>
    public async Task CheckMayChangeWorldAsync(string tool, CancellationToken ct)
    {
        if (AllowOwnWorld)
            return;
        using Se2Client client = Connect();
        WorldStateResult world;
        try { world = await client.GetWorldStateAsync(ct); }
        catch (Se2RpcException ex)
        {
            throw new ToolException($"{tool} was not run, because the game doesn't say whose world is open: {CallFilter.Describe(tool, ex)}");
        }
        if (world is { State: "loaded", LoadedByAgent: false })
            throw new ToolException($"{tool} is refused: the user opened this world, and this server only changes worlds it loaded itself. Tools that only read still work. Only the user can allow it, by adding --allow-own-world to this server's arguments in the MCP configuration.");
    }
}
