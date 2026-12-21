using System.Collections.Concurrent;
using System.Diagnostics;
using Keen.VRage.Core;
using Keen.VRage.DCS.Components;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Library.Mathematics;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Agent.Game;

/// <summary>
/// wait.until: conditions checked on the server scene thread after every server tick. A paused game
/// doesn't tick the simulation, so nothing changes and the wait runs into its timeout.
/// </summary>
internal static class Waits
{
    /// <summary>Re-resolve a missing entity every N ticks (an id or name lookup scans every entity).</summary>
    private const int ResolveEvery = 10;
    /// <summary>At most this many full entity scans per server tick, shared by all waiters.</summary>
    private const int MaxResolvesPerTick = 2;
    public const int MaxWaiters = 32;

    private static readonly ConcurrentQueue<Waiter> Incoming = new();
    private static readonly List<Waiter> Active = new(); // server thread only
    private static int _count;
    private static int _resolvesLeft; // server thread only

    private sealed class Waiter
    {
        public required WaitCondition Condition;
        public required EntitySelector Selector;
        public readonly TaskCompletionSource<WaitResult> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly Stopwatch Clock = Stopwatch.StartNew();
        public long StartTick = -1;
        public Entity? Entity;
        public int SinceResolve = ResolveEvery; // resolve on the first tick
        public volatile string? LastValue; // boxed double as text keeps it atomic
        public volatile bool Abandoned;
    }

    public static async Task<WaitResult> WaitAsync(WaitParams p)
    {
        if (p.Condition.Validate() is { } problem)
            throw new RpcException(ErrorCodes.InvalidParams, problem);
        if (p.TimeoutMs is < 1 or > 600_000)
            throw new RpcException(ErrorCodes.InvalidParams, "timeoutMs must be 1..600000.");
        if (Interlocked.Increment(ref _count) > MaxWaiters)
        {
            Interlocked.Decrement(ref _count);
            throw new RpcException(ErrorCodes.InvalidParams, $"Too many concurrent waits (max {MaxWaiters}).");
        }
        var w = new Waiter { Condition = p.Condition, Selector = EntitySelector.Parse(p.Condition.Entity) };
        long startTicks = Sim.Ticks;
        try
        {
            Incoming.Enqueue(w);
            using var cts = new CancellationTokenSource();
            var finished = await Task.WhenAny(w.Done.Task, Task.Delay(p.TimeoutMs, cts.Token)).ConfigureAwait(false);
            cts.Cancel();
            if (finished == w.Done.Task)
                return await w.Done.Task.ConfigureAwait(false);
            w.Abandoned = true;
            return new WaitResult
            {
                Met = false,
                ElapsedMs = w.Clock.ElapsedMilliseconds,
                Ticks = Sim.Ticks - startTicks,
                LastValue = double.TryParse(w.LastValue, out var v) ? v : null,
                Detail = Sim.Paused ? "Timed out; the game is paused, so the simulation did not advance." : "Timed out.",
            };
        }
        finally
        {
            Interlocked.Decrement(ref _count);
        }
    }

    /// <summary>Server scene thread, after every server tick.</summary>
    public static void Evaluate(Session server)
    {
        while (Incoming.TryDequeue(out var n))
        {
            n.StartTick = Sim.Ticks;
            lock (Active)
                Active.Add(n);
        }
        if (Active.Count == 0)
            return;
        _resolvesLeft = MaxResolvesPerTick;
        lock (Active)
        for (int i = Active.Count - 1; i >= 0; i--)
        {
            var w = Active[i];
            if (w.Abandoned || w.Done.Task.IsCompleted)
            {
                Active.RemoveAt(i);
                continue;
            }
            try
            {
                if (Check(server, w) is { } result)
                {
                    w.Done.TrySetResult(result);
                    Active.RemoveAt(i);
                }
            }
            catch (Exception ex)
            {
                w.Done.TrySetException(ex is RpcException ? ex : new RpcException(ErrorCodes.InternalError, ex.Message));
                Active.RemoveAt(i);
            }
        }
    }

    private static WaitResult? Check(Session server, Waiter w)
    {
        // Keep the resolved entity while it lives; look again (throttled) when it is missing.
        bool resolvedNow = false;
        if (w.Entity != null && !World.InScene(server, w.Entity))
            w.Entity = null;
        if (w.Entity == null && ++w.SinceResolve >= ResolveEvery && _resolvesLeft-- > 0)
        {
            w.SinceResolve = 0;
            w.Entity = World.Resolve(server, w.Selector);
            resolvedNow = true;
        }

        var c = w.Condition;
        switch (c.Kind)
        {
            case WaitKinds.Exists:
                return w.Entity != null ? Met(w, null, $"{w.Selector} exists ({w.Entity.DEntity}).") : null;
            case WaitKinds.Gone:
                return w.Entity == null && resolvedNow ? Met(w, null, $"{w.Selector} is gone.") : null;
        }

        if (w.Entity == null || !w.Entity.Data.TryGet<WorldTransform>(out var wt))
            return null;

        if (c.Kind == WaitKinds.Near)
        {
            double d = World.Distance(wt.Position, World.ToVector3D(c.Point!));
            w.LastValue = d.ToString("R");
            return d <= c.Radius ? Met(w, d, $"{d:0.##} m from the point.") : null;
        }

        Vector3D? v = World.Velocity(w.Entity);
        if (v == null)
            throw new RpcException(ErrorCodes.InvalidParams, $"{w.Selector} has no rigid body, so it has no speed to wait on.");
        double speed = Math.Sqrt(v.Value.X * v.Value.X + v.Value.Y * v.Value.Y + v.Value.Z * v.Value.Z);
        w.LastValue = speed.ToString("R");
        bool met = c.Kind == WaitKinds.Slow ? speed <= c.MaxSpeed : speed >= c.MinSpeed;
        return met ? Met(w, speed, $"speed {speed:0.###} m/s.") : null;
    }

    private static WaitResult Met(Waiter w, double? value, string detail) => new()
    {
        Met = true,
        ElapsedMs = w.Clock.ElapsedMilliseconds,
        Ticks = Sim.Ticks - w.StartTick,
        LastValue = value,
        Detail = detail,
    };

    /// <summary>World unloaded. Any thread; the server thread no longer ticks.</summary>
    public static void FailAll()
    {
        var gone = new RpcException(ErrorCodes.NoWorldLoaded, "The world was unloaded while waiting.");
        while (Incoming.TryDequeue(out var w))
            w.Done.TrySetException(gone);
        // Active is server-thread owned; the tick has stopped, so failing is safe. Clear on next use.
        Waiter[] active;
        lock (Active)
            active = Active.ToArray();
        foreach (var w in active)
            w.Done.TrySetException(gone);
    }
}
