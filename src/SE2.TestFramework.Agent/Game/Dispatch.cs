using System.Collections.Concurrent;
using Keen.VRage.Core;
using Keen.VRage.Library.Utils;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Agent.Game;

/// <summary>
/// Runs RPC work on the right game thread and hands the result back to the (thread-pool) caller.
///
/// - <see cref="OnEngine{T}"/>: the engine thread's UpdateQueue (no scene data: it is not a DCS thread).
/// - <see cref="OnClientTick{T}"/>: right after the CLIENT scene's tick (client entities, local player).
/// - <see cref="OnServerTick{T}"/>: right after the single-player SERVER scene's tick, from the
///   Scene.Tick postfix in Hooks. The UpdateQueue is NOT the server scene's DCS thread, so server
///   reads (GetEntitiesOfType, entity data) must run here (skill cookbook, 4.0 notes).
///
/// A call that is meant for one world (<see cref="ExpectedWorld"/>) is checked again in the job itself, right before its
/// work: the player may have opened another world since.
/// All time out with <see cref="ErrorCodes.EngineTimeout"/>; work that times out before it starts is skipped.
/// </summary>
internal static class Dispatch
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    private static readonly ConcurrentQueue<IJob> ServerQueue = new();
    private static readonly ConcurrentQueue<IJob> ClientQueue = new();

    public static Task<T> OnEngine<T>(Func<T> work, TimeSpan? timeout = null)
    {
        if (!VRageCore.HasValue)
            throw new RpcException(ErrorCodes.InternalError, "Engine is not running.");
        var job = new Job<T>(InExpectedWorld(work));
        Singleton<VRageCore>.Instance.UpdateQueue.Enqueue(job.Run);
        return job.WaitAsync(timeout ?? DefaultTimeout, "engine thread");
    }

    public static Task<T> OnServerTick<T>(Func<T> work, TimeSpan? timeout = null)
    {
        if (!Hooks.ServerTick.On)
            throw new RpcException(ErrorCodes.FeatureUnavailable, $"Server tick hook is OFF: {Hooks.ServerTick.OffReason}");
        var job = new Job<T>(InExpectedWorld(work));
        ServerQueue.Enqueue(job);
        return job.WaitAsync(timeout ?? DefaultTimeout, "server tick (is the game paused or still loading?)");
    }

    public static Task<T> OnClientTick<T>(Func<T> work, TimeSpan? timeout = null)
    {
        if (!Hooks.ServerTick.On)
            throw new RpcException(ErrorCodes.FeatureUnavailable, $"Scene tick hook is OFF: {Hooks.ServerTick.OffReason}");
        var job = new Job<T>(InExpectedWorld(work));
        ClientQueue.Enqueue(job);
        return job.WaitAsync(timeout ?? DefaultTimeout, "client tick (is the game paused or still loading?)");
    }

    /// <summary>Reads the wanted world here: the game's threads don't have the caller's context.</summary>
    private static Func<T> InExpectedWorld<T>(Func<T> work)
    {
        if (ExpectedWorld.Id is not { } id)
            return work;
        return () =>
        {
            Worlds.Demand(id);
            return work();
        };
    }

    /// <summary>Called on the server scene's thread right after its tick. Keep it cheap.</summary>
    internal static void DrainServer() => Drain(ServerQueue);

    /// <summary>Called on the client scene's thread right after its tick.</summary>
    internal static void DrainClient() => Drain(ClientQueue);

    private static void Drain(ConcurrentQueue<IJob> queue)
    {
        // Only what was queued before this drain started, so a flood can't stall a tick forever.
        int n = queue.Count;
        while (n-- > 0 && queue.TryDequeue(out var job))
            job.Run();
    }

    /// <summary>Drops queued scene work (leaving the world): callers get a clean error.</summary>
    internal static void FailPendingSceneWork()
    {
        var gone = new RpcException(ErrorCodes.NoWorldLoaded, "The world was unloaded before the command ran.");
        while (ServerQueue.TryDequeue(out var job))
            job.Fail(gone);
        while (ClientQueue.TryDequeue(out var job))
            job.Fail(gone);
    }

    private interface IJob
    {
        void Run();
        void Fail(Exception ex);
    }

    private sealed class Job<T>(Func<T> work) : IJob
    {
        private readonly TaskCompletionSource<T> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _state; // 0 queued, 1 running/done, 2 abandoned

        public void Run()
        {
            if (Interlocked.CompareExchange(ref _state, 1, 0) != 0)
                return;
            try { _tcs.TrySetResult(work()); }
            catch (Exception ex) { _tcs.TrySetException(ex); }
        }

        public void Fail(Exception ex)
        {
            if (Interlocked.CompareExchange(ref _state, 1, 0) == 0)
                _tcs.TrySetException(ex);
        }

        public async Task<T> WaitAsync(TimeSpan timeout, string where)
        {
            using (var cts = new CancellationTokenSource())
            {
                var done = await Task.WhenAny(_tcs.Task, Task.Delay(timeout, cts.Token)).ConfigureAwait(false);
                cts.Cancel(); // don't leave a timer behind per call
                if (done != _tcs.Task && Interlocked.CompareExchange(ref _state, 2, 0) == 0)
                    throw new RpcException(ErrorCodes.EngineTimeout, $"Timed out after {timeout.TotalSeconds:0.#}s waiting for the {where}.");
            }

            return await _tcs.Task.ConfigureAwait(false);
        }
    }
}
