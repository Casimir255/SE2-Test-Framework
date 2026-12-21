using SE2.TestFramework.Client;
using SE2.TestFramework.Mods;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Sdk;

/// <summary>How to start the game for a test run.</summary>
public sealed record Se2GameOptions
{
    /// <summary>Plugin DLLs under test.</summary>
    public List<string> Plugins { get; init; } = new();
    /// <summary>
    /// Folders of content mods under test, the ones with the .vrgproj file. The world is loaded with them. A mod with
    /// <see cref="ModLint"/> errors, or one that is not built, is refused before the game starts.
    /// </summary>
    public List<string> Mods { get; init; } = new();
    /// <summary>Start also with a mod that <see cref="ModLint"/> finds errors in.</summary>
    public bool SkipLint { get; init; }
    /// <summary>Content world to boot into. It is a throwaway: autosave is off and nothing saves it.</summary>
    public string Scenario { get; init; } = "EmptyWorld";
    public string? AgentDir { get; init; }
    public TimeSpan StartTimeout { get; init; } = TimeSpan.FromMinutes(5);
    /// <summary>Start the game with arguments, also when the loader is set up ('se2test setup'). Steam asks to accept them.</summary>
    public bool Direct { get; init; }
    /// <summary>Leave the game open after the tests, to look around. The next run needs it closed.</summary>
    public bool KeepOpen { get; init; }
}

/// <summary>A game process started for tests, in a throwaway world. Closing it never saves.</summary>
public sealed class Se2Game : IAsyncDisposable
{
    private readonly bool _keepOpen;
    private readonly Action<string>? _log;

    public Se2Client Client { get; }

    private Se2Game(Se2Client client, bool keepOpen, Action<string>? log)
    {
        Client = client;
        _keepOpen = keepOpen;
        _log = log;
    }

    /// <summary>Builds the agent, starts the game with it and the plugins, and waits for the world.</summary>
    public static async Task<Se2Game> StartAsync(Se2GameOptions options, Action<string>? log = null)
    {
        var launch = new LaunchOptions { Plugins = options.Plugins, Scenario = options.Scenario, AgentDir = options.AgentDir, Direct = options.Direct };
        ModLaunch? mods = options.Mods.Count > 0 ? ModLaunch.Prepare(options.Mods, options.SkipLint) : null;
        foreach (string warning in mods?.Warnings ?? [])
            log?.Invoke($"warning: {warning}");
        launch = mods?.Options(launch) ?? launch;
        var old = EndpointFile.TryRead(launch.EndpointFile);
        using SteamStart? steam = await GameLauncher.StartAsync(launch, log).ConfigureAwait(false);
        // Building the agent doesn't count.
        var deadline = DateTime.UtcNow + options.StartTimeout;
        var client = await GameLauncher.WaitForAgentAsync(old, launch.EndpointFile, options.StartTimeout, steam: steam).ConfigureAwait(false);
        var game = new Se2Game(client, options.KeepOpen, log);
        try
        {
            if (mods != null)
                await mods.LoadWorldAsync(client, options.Scenario, save: null, deadline).ConfigureAwait(false);
            else
                await GameLauncher.WaitForWorldAsync(client, deadline).ConfigureAwait(false);
            return game;
        }
        catch
        {
            await game.CloseAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_keepOpen)
            Client.Dispose();
        else
            await CloseAsync().ConfigureAwait(false);
    }

    private async Task CloseAsync()
    {
        try
        {
            if (await GameProcess.CloseAsync(Client, throwawayWorld: true).ConfigureAwait(false) is CloseResult.PlayersWorld or CloseResult.StillRunning)
                _log?.Invoke("The game stays open: the player has a world of their own open in it, and closing would lose unsaved progress.");
        }
        finally { Client.Dispose(); }
    }
}
