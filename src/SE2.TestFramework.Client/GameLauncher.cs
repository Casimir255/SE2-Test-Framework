using System.Diagnostics;
using System.Text.RegularExpressions;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Client;

public sealed record LaunchOptions
{
    /// <summary>Plugin DLLs to load after the agent: the ones under test.</summary>
    public List<string> Plugins { get; init; } = new();
    /// <summary>Boot into a throwaway copy of this content world, e.g. EmptyWorld. Never saved.</summary>
    public string? Scenario { get; init; }
    /// <summary>Boot into this save, with autosave off. Give this or <see cref="Scenario"/>.</summary>
    public string? World { get; init; }
    /// <summary>
    /// More folders for the game to look for local mods in, for this run only. Not with a world or scenario: the game
    /// can't start into one with mods. ModLaunch fills this in, and loads the world afterwards.
    /// </summary>
    public List<string> ModSearchDirs { get; init; } = new();
    /// <summary>Folder of the SE2.TestFramework.Agent project. Default: SE2TEST_AGENT_DIR, else found by
    /// walking up from the program and the current folder.</summary>
    public string? AgentDir { get; init; }
    /// <summary>Start the last agent build instead of building it again.</summary>
    public bool NoBuild { get; init; }
    /// <summary>Let the game send Keen its diagnostic report when it closes.</summary>
    public bool CrashReports { get; init; }
    public string? EndpointFile { get; init; }
    /// <summary>Start the game with arguments, also when the loader is set up. Steam asks to accept them.</summary>
    public bool Direct { get; init; }
    /// <summary>Null: <see cref="SteamWay.Default"/>.</summary>
    internal SteamWay? Steam { get; init; }
}

/// <summary>
/// Builds and deploys the agent (run-game.ps1) and starts the game with it: through Steam when the loader is set up, else
/// with arguments.
/// </summary>
public static class GameLauncher
{
    public const string AgentDirVariable = "SE2TEST_AGENT_DIR";

    public static string? FindAgentDir()
    {
        if (Environment.GetEnvironmentVariable(AgentDirVariable) is { Length: > 0 } fromEnv)
            return fromEnv;
        foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "src", "SE2.TestFramework.Agent");
                if (File.Exists(Path.Combine(candidate, "run-game.ps1")))
                    return candidate;
            }
        }
        return null;
    }

    /// <summary>
    /// Arguments for powershell.exe. Separate from starting it, so tests can check them. <paramref name="deployOnly"/>: only
    /// build and deploy the agent, the rest goes into the request for the loader.
    /// </summary>
    public static List<string> BuildArguments(string script, LaunchOptions o, bool deployOnly = false)
    {
        if (o.World != null && o.Scenario != null)
            throw new ArgumentException("Give a world or a scenario, not both.");
        if (o.ModSearchDirs.Count > 0 && (o.World != null || o.Scenario != null))
            throw new ArgumentException("The game can't start straight into a world with mods. Start it without a world, and load that one with the mods.");
        if (o.ModSearchDirs.Find(d => d.Contains(';') || !Path.IsPathFullyQualified(d) || Path.EndsInDirectorySeparator(d)) is { } dir)
            throw new ArgumentException($"The game can't look for mods in '{dir}'.");
        var args = new List<string> { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script };
        if (o.NoBuild)
            args.Add("-NoBuild");
        if (deployOnly)
        {
            if (o.Plugins.Select(Path.GetFullPath).FirstOrDefault(p => !File.Exists(p)) is { } gone)
                throw new FileNotFoundException($"Plugin not found: {gone}. Build it first.", gone);
            args.Add("-DeployOnly");
            return args;
        }
        if (o.CrashReports)
            args.Add("-CrashReports");
        if (o.World != null)
            args.AddRange(["-World", o.World]);
        if (o.Scenario != null)
            args.AddRange(["-Scenario", o.Scenario]);
        if (o.ModSearchDirs.Count > 0)
            args.AddRange(["-ModDirs", string.Join(';', o.ModSearchDirs)]);
        if (o.Plugins.Count > 0)
        {
            var paths = new List<string>();
            foreach (string plugin in o.Plugins)
            {
                string full = Path.GetFullPath(plugin);
                if (!File.Exists(full))
                    throw new FileNotFoundException($"Plugin not found: {full}. Build it first.", full);
                if (full.Contains(';'))
                    throw new ArgumentException($"The game splits plugin paths on ';', so this one can't be loaded: {full}");
                paths.Add(full);
            }
            args.AddRange(["-Plugins", string.Join(';', paths)]);
        }
        return args;
    }

    /// <summary>
    /// Starts the game and waits until the agent answers and every plugin under test is loaded.
    /// Fails if the game is already running: the agent DLL is locked then, and it is not ours to close.
    /// </summary>
    public static async Task<Se2Client> LaunchAsync(LaunchOptions options, TimeSpan timeout, Action<string>? log = null, CancellationToken ct = default)
    {
        var old = EndpointFile.TryRead(options.EndpointFile);
        var steam = await StartAsync(options, log, ct).ConfigureAwait(false);
        return await WaitForAgentAsync(old, options.EndpointFile, timeout, ct, steam: steam).ConfigureAwait(false);
    }

    /// <summary>
    /// Starts the game without waiting for the agent. Returns the start through Steam, for <see cref="WaitForAgentAsync"/>.
    /// Null: the game was started directly.
    /// </summary>
    public static async Task<SteamStart?> StartAsync(LaunchOptions options, Action<string>? log = null, CancellationToken ct = default)
    {
        string? agentDir = options.AgentDir ?? FindAgentDir();
        string? script = agentDir == null ? null : Path.Combine(agentDir, "run-game.ps1");
        if (script == null || !File.Exists(script))
            throw new FileNotFoundException($"Cannot find src\\SE2.TestFramework.Agent\\run-game.ps1. Run from the se2-test-framework repo, or point {AgentDirVariable} at the agent project folder.");

        SteamWay way = options.Steam ?? SteamWay.Default;
        string? whyDirect = SteamStart.WhyNot(way, options with { AgentDir = agentDir });
        if (!string.IsNullOrEmpty(whyDirect))
            log?.Invoke(whyDirect);
        // The loader would follow it in the game that is started here.
        if (whyDirect != null)
            SteamStart.DropRequest(way.Files);
        else if (new LoaderSetup(way.Files).IsOutdated(agentDir!))
            log?.Invoke("The installed loader is older than this repo's. Run 'se2test setup' to update it.");
        var (exit, output) = await RunAsync(BuildArguments(script, options, deployOnly: whyDirect == null), log, ct).ConfigureAwait(false);
        if (exit != 0)
            throw new InvalidOperationException($"run-game.ps1 failed (exit {exit}):{Environment.NewLine}{string.Join(Environment.NewLine, output.TakeLast(30))}");
        if (whyDirect != null)
            return null;
        SteamStart start = SteamStart.Begin(way, options, SteamStart.AgentDll(agentDir!));
        log?.Invoke("Asked Steam to start the game.");
        return start;
    }

    /// <summary>Builds the loader plugin and returns the DLL. It needs the installed game, as the agent does.</summary>
    public static async Task<string> BuildLoaderAsync(string agentDir, Action<string>? log = null, CancellationToken ct = default)
    {
        string project = LoaderSetup.ProjectDir(agentDir);
        if (!Directory.Exists(project))
            throw new LaunchException($"Cannot find the loader project {project}.");
        var (exit, output) = await RunAsync(["build", project, "-c", "Release", "--nologo", "-v", "q"], log, ct, "dotnet").ConfigureAwait(false);
        if (exit != 0)
            throw new LaunchException($"The loader did not build (exit {exit}):{Environment.NewLine}{string.Join(Environment.NewLine, output.TakeLast(30))}");
        return LoaderSetup.BuiltDll(agentDir);
    }

    /// <summary>
    /// The game's Game2 folder, as run-game.ps1 finds it: the remembered one, else through Steam. Null when neither works.
    /// </summary>
    public static async Task<string?> FindGameDirAsync(string agentDir, CancellationToken ct = default)
    {
        string remembered = Path.Combine(agentDir, "Game2Dir.local.props");
        if (File.Exists(remembered)
            && Regex.Match(await File.ReadAllTextAsync(remembered, ct).ConfigureAwait(false), "<Game2Dir>([^<]+)</Game2Dir>") is { Success: true } m
            && File.Exists(Path.Combine(m.Groups[1].Value, "Game2.Simulation.dll")))
            return m.Groups[1].Value;
        string script = Path.Combine(agentDir, "tools", "find-game.ps1");
        if (!File.Exists(script))
            return null;
        var (_, output) = await RunAsync(["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script], null, ct).ConfigureAwait(false);
        return output.Where(l => l.StartsWith("Steam|", StringComparison.Ordinal)).Select(l => l.Split('|')[1]).FirstOrDefault();
    }

    private static async Task<(int Exit, List<string> Output)> RunAsync(List<string> arguments, Action<string>? log, CancellationToken ct, string program = "powershell")
    {
        var psi = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string a in arguments)
            psi.ArgumentList.Add(a);

        var output = new List<string>();
        void Line(string? line)
        {
            if (line == null)
                return;
            lock (output)
                output.Add(line);
            log?.Invoke(line);
        }
        using var p = new Process { StartInfo = psi };
        p.OutputDataReceived += (_, e) => Line(e.Data);
        p.ErrorDataReceived += (_, e) => Line(e.Data);
        p.Start();
        // Its own empty input: a caller's may carry something else (the MCP server's protocol).
        p.StandardInput.Close();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        // Not WaitForExitAsync: that also waits for the output pipes to close, and the game inherits them.
        try
        {
            while (!p.HasExited)
                await Task.Delay(100, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // It would go on and start the game.
            try { p.Kill(); }
            catch (InvalidOperationException) { }
            throw;
        }
        await Task.Delay(300, ct).ConfigureAwait(false);
        lock (output)
            return (p.ExitCode, [.. output]);
    }

    /// <summary>
    /// Waits for a newer endpoint file than <paramref name="old"/> and a ping, then checks the plugins.
    /// <paramref name="answered"/> gets the endpoint as soon as the agent answers, whatever goes wrong after that.
    /// <paramref name="steam"/>: what <see cref="StartAsync"/> returned. Throws a <see cref="LaunchException"/> when that start failed.
    /// </summary>
    public static async Task<Se2Client> WaitForAgentAsync(EndpointInfo? old, string? endpointFile, TimeSpan timeout, CancellationToken ct = default,
        Action<EndpointInfo>? answered = null, SteamStart? steam = null)
    {
        var deadline = DateTime.UtcNow + timeout;
        if (steam != null)
            await steam.WaitForLoaderAsync(timeout, ct).ConfigureAwait(false);
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(1000, ct).ConfigureAwait(false);
            var ep = EndpointFile.TryRead(endpointFile);
            if (ep == null || (old != null && ep.Pid == old.Pid && ep.StartedAt == old.StartedAt))
                continue;
            // Another game than the one the loader answered from.
            if (steam?.Pid is { } pid && ep.Pid != pid)
                continue;
            using (var probe = new Se2Client(ep, timeout: TimeSpan.FromSeconds(5)))
            {
                try { await probe.PingAsync(ct).ConfigureAwait(false); }
                catch (Se2RpcException) { continue; }
            }
            answered?.Invoke(ep);
            var client = new Se2Client(ep);
            try
            {
                var failed = (await client.ListPluginsAsync(ct).ConfigureAwait(false)).Where(p => !p.Loaded).ToList();
                if (failed.Count > 0)
                    throw new PluginLoadException(failed);
                // Without its protections the agent loads nothing.
                if (steam != null && (await client.GetWorldStateAsync(ct).ConfigureAwait(false)).StartProblem is { } problem)
                    throw new LaunchException(problem);
                return client;
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }
        throw new TimeoutException($"The agent did not answer within {timeout.TotalSeconds:0}s. "
            + (steam != null ? "The loader started it, so look at the game window. "
                : "Steam may be waiting for you to accept its \"launch with custom arguments\" prompt. ")
            + $"If a plugin under test throws in its constructor, the game closes before the agent is up. See the newest logs in %APPDATA%\\SpaceEngineers2\\Temp\\Logs and %APPDATA%\\SpaceEngineers2\\TestAgent.");
    }

    /// <summary>
    /// Waits until the world the game was started into is loaded and the player has spawned. Looks at least once, also
    /// when the deadline has passed. Throws a <see cref="LaunchException"/> when the agent could not load it.
    /// </summary>
    public static async Task WaitForWorldAsync(Se2Client client, DateTime deadline, CancellationToken ct = default)
    {
        while (true)
        {
            WorldStateResult world = await client.GetWorldStateAsync(ct).ConfigureAwait(false);
            ThrowIfNotStarted(world);
            if (world.State == "loaded")
            {
                // The world counts as loaded before the player has spawned.
                try
                {
                    if ((await client.GetPlayerAsync(ct).ConfigureAwait(false)).Character != null)
                    {
                        // The player may have opened a world before the agent could load its own.
                        ThrowIfNotStarted(await WaitForOwnerAsync(client, ct).ConfigureAwait(false));
                        return;
                    }
                }
                catch (Se2RpcException ex) when (ex.Code is ErrorCodes.EngineTimeout or ErrorCodes.NoWorldLoaded or ErrorCodes.NotFound) { }
            }
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException("The game started, but the test world did not finish loading in time.");
            await Task.Delay(1000, ct).ConfigureAwait(false);
        }

        static void ThrowIfNotStarted(WorldStateResult world)
        {
            if (world.StartProblem != null)
                throw new LaunchException(world.StartProblem);
        }
    }

    /// <summary>
    /// The agent looks once a second whether the new world is the one the game was started into. Until then it counts as
    /// the player's own, and can't be unloaded or changed.
    /// </summary>
    private static async Task<WorldStateResult> WaitForOwnerAsync(Se2Client client, CancellationToken ct)
    {
        for (int i = 0; ; i++)
        {
            WorldStateResult world = await client.GetWorldStateAsync(ct).ConfigureAwait(false);
            if (i == 10 || world is not { State: "loaded", LoadedByAgent: false, StartProblem: null })
                return world;
            await Task.Delay(500, ct).ConfigureAwait(false);
        }
    }
}

/// <summary>The game started, but a plugin given to it did not load.</summary>
public sealed class PluginLoadException(IReadOnlyList<PluginInfo> plugins)
    : Exception("Not loaded: " + string.Join("; ", plugins.Select(p => $"{p.Path} ({p.Error})")))
{
    public IReadOnlyList<PluginInfo> Plugins { get; } = plugins;
}
