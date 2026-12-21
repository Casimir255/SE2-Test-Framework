using System.ComponentModel;
using System.Diagnostics;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Client;

/// <summary>The game can't be used for this test run. The message says what to do.</summary>
public sealed class LaunchException(string message) : InvalidOperationException(message);

/// <summary>What starting through Steam touches on this PC. Tests replace it, so they never start Steam or the game.</summary>
internal sealed record SteamWay
{
    public const string GameUrl = "steam://rungameid/1133870";

    public static SteamWay Default { get; set; } = new();

    public LaunchFiles Files { get; init; } = LaunchFiles.Default;
    /// <summary>No arguments: those are what Steam asks about.</summary>
    public Action<string> OpenUrl { get; init; } = url => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
    public Func<bool> IsGameRunning { get; init; } = GameProcess.IsRunning;
    public TimeProvider Clock { get; init; } = TimeProvider.System;
    public TimeSpan Poll { get; init; } = TimeSpan.FromSeconds(1);
    /// <summary>The loader answers a few seconds after the game's process shows up. A cold disk needs longer.</summary>
    public TimeSpan Silence { get; init; } = TimeSpan.FromSeconds(45);
    /// <summary>With the request taken and no game for this long, that game has closed.</summary>
    public TimeSpan Gone { get; init; } = TimeSpan.FromSeconds(5);
}

/// <summary>
/// One start of the game through Steam, without arguments. The loader plugin in Steam's Launch Options finds a request
/// file, and answers with a result file. When nobody waits any more the request is taken back, so that the player's next
/// start is a normal one: dispose it.
/// </summary>
public sealed class SteamStart : IDisposable
{
    private const string Withdrawn = "The request is withdrawn: if the game still starts, it starts normally. Close it then, and launch again.";


    private readonly SteamWay _way;
    private readonly LaunchRequest _request;
    private DateTimeOffset? _running, _taken, _closed;
    private bool _accepted;

    /// <summary>The game's process, once the loader answered.</summary>
    internal int? Pid { get; private set; }

    /// <summary>The caller goes on waiting after a timeout, so the request stays.</summary>
    internal bool KeepAfterTimeout { get; set; }

    private SteamStart(SteamWay way, LaunchRequest request) => (_way, _request) = (way, request);

    internal static string AgentDll(string agentDir) => Path.Combine(Path.GetFullPath(agentDir), "bin", "Deploy", "SE2.TestFramework.Agent.dll");

    /// <summary>Whoever waits for it: the game is started another way now.</summary>
    internal static void DropRequest(LaunchFiles files)
    {
        if (!File.Exists(files.Request))
            return;
        try { LaunchFile.Take(files.Request)?.Dispose(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new LaunchException($"The request of an earlier launch can't be deleted ({ex.Message.TrimEnd('.')}). Try again in {LaunchRequest.Lifetime.TotalMinutes:0} minutes.");
        }
    }

    public void Dispose()
    {
        if (!_accepted)
            _request.Withdraw(_way.Files);
    }

    /// <summary>Why this launch has to be the direct one, or null.</summary>
    internal static string? WhyNot(SteamWay way, LaunchOptions options)
    {
        if (options.Direct)
            return "";
        if (!File.Exists(way.Files.LoaderDll))
            return "Steam will ask to accept the launch arguments. To stop that, run 'se2test setup' once.";
        if (way.Files.FolderProblem() is { } folder)
            return $"Not through the loader, so Steam will ask to accept the launch arguments: {folder} 'se2test setup' may repair that.";
        // The agent's DLL may not be built yet.
        var problem = new[] { options.AgentDir == null ? null : LaunchFiles.LocalPathProblem(AgentDll(options.AgentDir)) }
            .Concat(options.Plugins.Select(p => LaunchRequest.DllProblem(Path.GetFullPath(p))))
            .Concat(options.ModSearchDirs.Select(LaunchFiles.LocalPathProblem)).FirstOrDefault(p => p != null);
        return problem == null ? null : $"Not through the loader, so Steam will ask to accept the launch arguments: {problem}";
    }

    /// <summary>Leaves the request and has Steam start the game.</summary>
    internal static SteamStart Begin(SteamWay way, LaunchOptions options, string agentDll)
    {
        if (way.IsGameRunning())
            throw new LaunchException("Space Engineers 2 is running. Close the game first.");
        DateTimeOffset now = way.Clock.GetUtcNow();
        LaunchRequest request = LaunchRequest.Create(now) with
        {
            Agent = Path.GetFullPath(agentDll),
            Plugins = [.. options.Plugins.Select(Path.GetFullPath)],
            ModDirs = [.. options.ModSearchDirs],
            World = options.World,
            Scenario = options.Scenario,
            CrashReports = options.CrashReports,
        };
        if (request.Problem(now) is { } problem)
            throw new LaunchException(problem);
        try { request.Write(way.Files); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            throw new LaunchException($"The game was not started: {ex.Message}");
        }
        try { way.OpenUrl(SteamWay.GameUrl); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            request.Withdraw(way.Files);
            throw new LaunchException($"Steam could not be asked to start the game: {ex.Message}. Is Steam installed? 'se2test launch --direct' starts the game itself.");
        }
        return new SteamStart(way, request);
    }

    /// <summary>
    /// Waits until the loader has taken over the start. Throws a <see cref="LaunchException"/> when that won't happen, and
    /// a <see cref="TimeoutException"/> when the time is up first. The request is taken back then, too.
    /// </summary>
    public async Task WaitForLoaderAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (!Look())
        {
            if (DateTime.UtcNow >= deadline)
            {
                if (!KeepAfterTimeout)
                    _request.Withdraw(_way.Files);
                throw new TimeoutException($"The game did not come up through the loader within {timeout.TotalSeconds:0}s. Steam may be updating it, or showing a question."
                    + (KeepAfterTimeout ? "" : " " + Withdrawn));
            }
            try { await Task.Delay(_way.Poll, ct).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                // Nobody waits for it any more: the player's next start must be a normal one.
                _request.Withdraw(_way.Files);
                throw;
            }
        }
    }

    /// <summary>One look at how far it is. True: the loader has added the agent.</summary>
    internal bool Look()
    {
        if (_accepted)
            return true;
        LaunchResult? answer = LaunchResult.TryRead(_way.Files, _request.Nonce);
        if (answer?.State == LaunchStates.Accepted)
        {
            Pid = answer.Pid;
            return _accepted = true;
        }
        if (answer?.State == LaunchStates.Refused)
            throw new LaunchException($"The game started without the agent. {answer.Message} Close the game before the next launch.");

        DateTimeOffset now = _way.Clock.GetUtcNow();
        bool running = _way.IsGameRunning();
        _running = running ? _running ?? now : null;
        if (!File.Exists(_way.Files.Request))
            return LookAfterTaken(now, running);
        if (LaunchFile.PeekNonce(_way.Files.Request) is { } nonce && nonce != _request.Nonce)
            throw new LaunchException("Another launch replaced this one.");
        bool silent = now - _running >= _way.Silence;
        if (!silent && (_running != null || now < _request.ExpiresAt))
            return false;
        // A loader has just taken it, or it is in use for a moment: look again.
        if (!_request.Withdraw(_way.Files))
            return false;
        if (_running == null)
            throw new LaunchException($"Steam did not start the game in {LaunchRequest.Lifetime.TotalMinutes:0} minutes. It may be updating it, syncing saves, or showing a question. " + Withdrawn);
        throw new LaunchException(answer?.State == LaunchStates.Waiting
            ? $"The game started, but the loader did not take the request: {answer.Message} Close the game and launch again, or use --direct."
            : "The game started, but the loader did not answer. Its line is probably missing in Steam: right-click Space Engineers 2 > Properties > General > Launch Options, and paste this line"
                + $" (it is also in {_way.Files.LaunchOptionsFile}):{Environment.NewLine}{_way.Files.LaunchOptionsLine}{Environment.NewLine}Close the game before the next launch. 'se2test launch --direct' works without it.");
    }

    /// <summary>The request is gone, so a loader has it, and there is no answer yet.</summary>
    private bool LookAfterTaken(DateTimeOffset now, bool running)
    {
        _taken ??= now;
        _closed = running ? null : _closed ?? now;
        if (now - _closed >= _way.Gone)
            throw new LaunchException($"The game took the request and closed while loading plugins. One of them may have crashed it: see {_way.Files.LoaderLog} and the newest log in %APPDATA%\\SpaceEngineers2\\Temp\\Logs.");
        if (running && now - _taken >= _way.Silence)
            throw new LaunchException($"The game took the request, but did not answer in {_way.Silence.TotalSeconds:0}s. A plugin may hang while it loads: look at the game window, and see {_way.Files.LoaderLog}. Close the game before the next launch.");
        return false;
    }
}
