using System.Diagnostics;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Client;

/// <summary>What closing needs from the game's process. Tests have their own, so they never touch a real game.</summary>
internal interface IClosable : IDisposable
{
    void CloseWindow();
    Task WaitForExitAsync(CancellationToken ct);
    void Kill();
}

public enum CloseResult
{
    Closed,
    /// <summary>It had already exited.</summary>
    NotRunning,
    /// <summary>The player has a world of their own open: left alone.</summary>
    PlayersWorld,
    /// <summary>It did not close by itself, and it may hold a world of the player's, so it was not killed.</summary>
    StillRunning,
}

/// <summary>Finds and closes the game's process.</summary>
public static class GameProcess
{
    public const string Name = "SpaceEngineers2";

    /// <summary>Whether any Space Engineers 2 runs on this computer, with or without the agent.</summary>
    public static bool IsRunning()
    {
        Process[] all = Process.GetProcessesByName(Name);
        foreach (Process p in all)
            p.Dispose();
        return all.Length > 0;
    }

    /// <summary>The game process that wrote the endpoint file, unless its id now belongs to something else.</summary>
    public static Process? Find(EndpointInfo endpoint)
    {
        try
        {
            var p = Process.GetProcessById(endpoint.Pid);
            if (p.ProcessName.Equals(Name, StringComparison.OrdinalIgnoreCase))
                return p;
            p.Dispose();
        }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { /* exited meanwhile */ }
        return null;
    }

    internal static IClosable? FindClosable(EndpointInfo endpoint) => Find(endpoint) is { } p ? new Closable(p) : null;

    /// <summary>
    /// Closes the game without saving: back to the menu, then the window, and after a minute the process is killed.
    /// Only for a game the caller started itself. It stops when the player has their own world open, and only kills when
    /// the world is known to be the agent's or there is none. <paramref name="throwawayWorld"/>: the caller knows that
    /// itself, also when the agent does not answer.
    /// </summary>
    public static Task<CloseResult> CloseAsync(Se2Client client, bool throwawayWorld = false) =>
        CloseAsync(client, FindClosable(client.Endpoint), throwawayWorld, TimeSpan.FromSeconds(60));

    internal static async Task<CloseResult> CloseAsync(Se2Client client, IClosable? game, bool throwawayWorld, TimeSpan patience)
    {
        if (game == null)
            return CloseResult.NotRunning;
        using var _ = game;
        try
        {
            bool? ours = await NothingToLoseAsync(client).ConfigureAwait(false);
            if (ours == false)
                return CloseResult.PlayersWorld;
            // Back to the menu first, without saving.
            try
            {
                await client.UnloadWorldAsync().ConfigureAwait(false);
                ours = true;
            }
            catch (Se2RpcException ex) when (ex.IsPlayersWorld) { return CloseResult.PlayersWorld; }
            catch (Exception ex) when (ex is Se2RpcException or HttpRequestException or IOException) { }
            game.CloseWindow();
            using var limit = new CancellationTokenSource(patience);
            try { await game.WaitForExitAsync(limit.Token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                // The player may have opened a world since.
                if (!(await NothingToLoseAsync(client).ConfigureAwait(false) ?? ours ?? throwawayWorld))
                    return CloseResult.StillRunning;
                // Our own process without a world of the player's: don't let it block the next run.
                game.Kill();
            }
            return CloseResult.Closed;
        }
        catch (InvalidOperationException) { return CloseResult.Closed; /* exited meanwhile */ }
    }

    /// <summary>Whether there is no world, or it is the agent's. Null when the agent doesn't say.</summary>
    private static async Task<bool?> NothingToLoseAsync(Se2Client client)
    {
        try
        {
            WorldStateResult world = await client.GetWorldStateAsync().ConfigureAwait(false);
            return world.State != "loaded" || world.LoadedByAgent;
        }
        catch (Exception ex) when (ex is Se2RpcException or HttpRequestException or IOException) { return null; }
    }

    private sealed class Closable(Process process) : IClosable
    {
        public void CloseWindow() => process.CloseMainWindow();
        public Task WaitForExitAsync(CancellationToken ct) => process.WaitForExitAsync(ct);
        public void Kill() => process.Kill();
        public void Dispose() => process.Dispose();
    }
}
