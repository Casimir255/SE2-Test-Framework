using Keen.Game2.Simulation.RuntimeSystems;
using Keen.VRage.Core.Game.Systems;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Agent.Game;

/// <summary>
/// Pause, resume and frame stepping. Verified against 4.1.1.97 by decompile:
///   IPause (Game2.Simulation, public) is the session's external service; its Paused setter maps to
///   TickManagementComponent.Pause, which pauses both the in-process server and the client (the same
///   switch the in-game menu's auto-pause uses, AutoPauseWorldComponent.PauseCounter).
///   WorldTickComponent.Tick calls Session.Update -> Scene.Tick even while paused (scene jobs are
///   disabled by PauseManager), so our Scene.Tick postfix still runs and can unpause.
///   The game ticks the server at most once per engine frame, so a step of N frames is N real ticks.
/// There is no simulation-speed setting, and no public tick counter: <see cref="Ticks"/> is ours.
/// </summary>
internal static class Sim
{
    private static long _ticks;
    private static int _stepRemaining; // server thread only
    private static TaskCompletionSource<SimState>? _stepDone; // server thread only
    private static volatile bool _paused;
    private static int _pausedWhileStepping; // server thread only
    private const int MaxPausedTicksWhileStepping = 30;

    /// <summary>Unpaused server ticks seen since the agent started.</summary>
    public static long Ticks => Interlocked.Read(ref _ticks);
    public static bool Paused => _paused;

    private static IPause PauseOf(Session server) =>
        server.ExternalServices.Get<IPause>()
        ?? throw new RpcException(ErrorCodes.FeatureUnavailable, "The server session has no IPause service.");

    /// <summary>Server scene thread, every tick (Hooks), before queued RPC work runs.</summary>
    public static void OnServerTick(Session server)
    {
        IPause pause;
        try { pause = server.ExternalServices.Get<IPause>(); }
        catch (Exception) { return; }
        if (pause == null)
            return;
        bool paused = pause.Paused;
        _paused = paused;
        if (paused)
        {
            // Something else paused the game mid-step (the in-game menu's auto-pause): give up.
            if (_stepRemaining > 0 && ++_pausedWhileStepping >= MaxPausedTicksWhileStepping)
                CancelStep(server, "The game was paused by something else during the step (in-game menu open?).");
            return;
        }
        _pausedWhileStepping = 0;
        Interlocked.Increment(ref _ticks);
        if (_stepRemaining > 0 && --_stepRemaining == 0)
        {
            // Set before the tick ends, so the engine reads it at the next frame's BeforeTick.
            pause.Paused = true;
            _paused = true;
            var done = _stepDone;
            _stepDone = null;
            done?.TrySetResult(State(server));
        }
    }

    /// <summary>Server thread.</summary>
    public static SimState State(Session server) => new()
    {
        Paused = PauseOf(server).Paused,
        Tick = Ticks,
        Speed = null,
        Note = _stepRemaining > 0 ? $"stepping, {_stepRemaining} frames left" : null,
    };

    /// <summary>Server thread.</summary>
    public static SimState SetPaused(Session server, bool paused)
    {
        CancelStep(server, paused ? "Paused while stepping." : "Resumed while stepping.");
        PauseOf(server).Paused = paused;
        _paused = paused;
        return State(server);
    }

    /// <summary>Server thread. Returns a task that completes after <paramref name="frames"/> server ticks.</summary>
    public static Task<SimState> BeginStep(Session server, int frames)
    {
        IPause pause = PauseOf(server);
        if (!pause.Paused)
            throw new RpcException(ErrorCodes.InvalidParams, "sim.step needs a paused game: call sim.pause first.");
        if (_stepRemaining > 0)
            throw new RpcException(ErrorCodes.InvalidParams, "A step is already running.");
        _stepRemaining = frames;
        _pausedWhileStepping = 0;
        _stepDone = new TaskCompletionSource<SimState>(TaskCreationOptions.RunContinuationsAsynchronously);
        pause.Paused = false;
        _paused = false;
        return _stepDone.Task;
    }

    /// <summary>Server thread.</summary>
    public static void CancelStep(Session server, string why)
    {
        if (_stepRemaining == 0)
            return;
        _stepRemaining = 0;
        var done = _stepDone;
        _stepDone = null;
        done?.TrySetException(new RpcException(ErrorCodes.InvalidParams, why));
    }

    /// <summary>World unloaded: no tick will finish the step.</summary>
    public static void Reset()
    {
        _stepRemaining = 0;
        var done = Interlocked.Exchange(ref _stepDone, null);
        done?.TrySetException(new RpcException(ErrorCodes.NoWorldLoaded, "The world was unloaded during the step."));
        _paused = false;
    }
}
