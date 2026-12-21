using System.Diagnostics;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Cockpit;
using Keen.Game2.Simulation.GameSystems.Movement;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.Movement;
using Keen.Game2.Simulation.WorldObjects.Shared;
using Keen.Game2.Simulation.WorldObjects.Shared.Movement;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using SE2.TestFramework.Protocol;
using KeenTask = Keen.VRage.Library.Threading.Task;
using static Keen.VRage.Library.Threading.TaskExtensions;

namespace SE2.TestFramework.Agent.Game;

/// <summary>
/// Flying a grid, and the local player's seat. Server tick unless noted. Verified against 4.1.1.97 by decompile:
///   ControlData.Movement (ThrustComponent) and AngularControlData.TargetAngularVelocity (GridGyroscopesComponent), in the
///   grid's own axes, are what CockpitInputHandlerComponent sets on the grid (client, then synced to the server).
///   Nothing resets them on a grid nobody sits in.
///   Every seat has that input handler, so whoever sits on a grid counts as its pilot.
///   TargetControlData overrides AngularControlData, and is removed when the pilot leaves.
///   The "use" key enters and leaves a seat on the CLIENT: UsePilotableAction calls CockpitControllableComponent.TryPilotAsync,
///   CockpitInputHandlerComponent calls TryUnpilotAsync. Both are network stories that move to the server by themselves.
/// </summary>
internal static class Ships
{
    /// <summary>Real time without a single simulated tick (paused, nobody stepping) before a control gives up.</summary>
    private static readonly TimeSpan Stalled = TimeSpan.FromSeconds(15);
    /// <summary>How long the server tick gets to reset the inputs of a cancelled control.</summary>
    private static readonly TimeSpan ResetTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan SeatTimeout = TimeSpan.FromSeconds(10);

    private sealed record Cancellation(int Code, string Why);

    private sealed class Control
    {
        public required Session Session;
        public required Entity Grid;
        public required string Id;
        public required string? Name;
        public required ShipControlParams Request;
        public required ControlData Move;
        public required AngularControlData Turn;
        public required ShipMotion Before;
        public required long StartTick;
        public required string? Note;
        public volatile Cancellation? Cancelled;
        public readonly TaskCompletionSource<ShipControlResult> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Held => (int)Math.Min(Sim.Ticks - StartTick, Request.Ticks);
    }

    private static readonly List<Control> Active = new(); // lock it: the engine thread clears it on unload

    // ---------------- ship.control ----------------

    /// <summary>Any thread. Never waits much longer than <see cref="ShipControlParams.LongestRun"/>.</summary>
    public static async Task<ShipControlResult> ControlAsync(ShipControlParams p, CancellationToken ct)
    {
        Control c = await Dispatch.OnServerTick(() => Start(Sessions.Server ?? throw NoServer(), p));
        long lastTick = Sim.Ticks;
        var total = Stopwatch.StartNew();
        var idle = Stopwatch.StartNew(); // since the last tick, then since the cancellation
        while (await Task.WhenAny(c.Done.Task, Task.Delay(PollInterval)) != c.Done.Task)
        {
            if (c.Cancelled is { } cancelled)
            {
                if (idle.Elapsed > ResetTimeout)
                    throw new RpcException(cancelled.Code, $"{cancelled.Why} The server is not ticking, so the inputs are reset on its next tick.");
                continue;
            }
            if (Sim.Ticks != lastTick)
            {
                lastTick = Sim.Ticks;
                idle.Restart();
            }
            string progress = $"after {c.Held} of {p.Ticks} ticks";
            Cancellation? cancel = ct.IsCancellationRequested ? new(ErrorCodes.InternalError, $"The agent is shutting down; control ended {progress}.")
                : idle.Elapsed > Stalled ? new(ErrorCodes.EngineTimeout, Sim.Paused
                    ? $"The game stayed paused for {Stalled.TotalSeconds:0}s; control ended {progress}. Call {Methods.SimStep} or {Methods.SimResume} while {Methods.ShipControl} is running."
                    : $"No server tick for {Stalled.TotalSeconds:0}s; control ended {progress}.")
                : total.Elapsed > ShipControlParams.LongestRun(p.Ticks) ? new(ErrorCodes.EngineTimeout, $"The game runs too slowly or keeps being paused; control ended {progress}.")
                : null;
            if (cancel != null)
            {
                c.Cancelled = cancel;
                idle.Restart();
            }
        }
        return await c.Done.Task;
    }

    private static Control Start(Session server, ShipControlParams p)
    {
        Entity e = Grid(server, p.Grid).Entity;
        Vec3 move = p.Move ?? Vec3.Zero;
        if (IsStatic(e))
            throw new RpcException(ErrorCodes.InvalidParams, $"{p.Grid} is a static grid (a station); it can't be flown.");
        if (TakenSeat(server, e) is { } seat)
            throw new RpcException(ErrorCodes.InvalidParams, $"{p.Grid} has a pilot, {PilotName(seat)}, whose inputs would replace these. {Methods.PlayerStand} takes the local player out of the seat.");
        if (e.Data.Has<TargetControlData>())
            throw new RpcException(ErrorCodes.InvalidParams, $"Something else in the game is steering {p.Grid} right now.");
        Vec3 angular = ShipAxes.ToAngular(p.Rotate ?? TurnRate.Zero);
        double rate = angular.DistanceTo(Vec3.Zero);
        double limit = server.Get<IVelocityLimitProvider>().AngularVelocityLimit;
        if (rate > limit + 1e-6)
            throw new RpcException(ErrorCodes.InvalidParams, FormattableString.Invariant($"That turns at {rate:0.###} rad/s in total; this world allows {limit:0.###}."));

        lock (Active)
        {
            if (Active.Find(a => a.Grid.DEntity == e.DEntity) is { } other)
                throw new RpcException(ErrorCodes.InvalidParams, $"{p.Grid} is already being controlled ({other.Held} of {other.Request.Ticks} ticks). Wait for it, or call {Methods.ShipStop}.");
            var c = new Control
            {
                Session = server,
                Grid = e,
                Id = e.DEntity.ToString(),
                Name = World.NameOf(e),
                Request = p,
                Move = new ControlData { Movement = ToVector3(move) },
                Turn = new AngularControlData { TargetAngularVelocity = ToVector3(angular) },
                Before = Motion(e),
                StartTick = Sim.Ticks,
                Note = Doubts(e, move, rate > 0),
            };
            try { Write(c); }
            catch (Exception) { Reset(e); throw; }
            Active.Add(c);
            return c;
        }
    }

    /// <summary>Server scene thread, after every server tick, also while paused.</summary>
    public static void OnServerTick(Session server)
    {
        lock (Active)
            for (int i = Active.Count - 1; i >= 0; i--)
                if (!KeepGoing(server, Active[i]))
                    Active.RemoveAt(i);
    }

    private static bool KeepGoing(Session server, Control c)
    {
        try
        {
            if (!ReferenceEquals(server, c.Session))
                return Fail(c, ErrorCodes.NoWorldLoaded, $"The world was unloaded during {Methods.ShipControl}.");
            // Its data went with it, so there is nothing left to reset.
            if (!World.InScene(server, c.Grid))
                return Fail(c, ErrorCodes.NotFound, $"The grid disappeared after {c.Held} of {c.Request.Ticks} ticks.");
            // The game has put the pilot's inputs in place of ours: leave those alone.
            if (TakenSeat(server, c.Grid) != null)
                return Fail(c, ErrorCodes.InvalidParams, $"A pilot took over after {c.Held} of {c.Request.Ticks} ticks.");
            if (c.Cancelled is { } cancelled)
            {
                Reset(c.Grid);
                return Fail(c, cancelled.Code, cancelled.Why);
            }
            if (c.Held < c.Request.Ticks)
            {
                Write(c);
                return true;
            }
            Finish(c, stopped: false);
            return false;
        }
        catch (Exception ex)
        {
            Reset(c.Grid);
            return Fail(c, ErrorCodes.InternalError, $"{Methods.ShipControl} failed after {c.Held} of {c.Request.Ticks} ticks: {ex.Message}");
        }
    }

    /// <summary>Always false: the control is over.</summary>
    private static bool Fail(Control c, int code, string why)
    {
        c.Done.TrySetException(new RpcException(code, why));
        return false;
    }

    private static ShipMotion Finish(Control c, bool stopped)
    {
        // Reset first: a failed read must not leave the ship flying.
        Reset(c.Grid);
        ShipMotion after = Motion(c.Grid);
        c.Done.TrySetResult(new ShipControlResult
        {
            GridId = c.Id,
            GridName = c.Name,
            TicksRequested = c.Request.Ticks,
            TicksHeld = c.Held,
            Stopped = stopped,
            Before = c.Before,
            After = after,
            Note = c.Note,
        });
        return after;
    }

    /// <summary>World unloaded. Any thread; the server no longer ticks and the grids' data is gone with it.</summary>
    public static void FailAll()
    {
        lock (Active)
        {
            foreach (Control c in Active)
                Fail(c, ErrorCodes.NoWorldLoaded, $"The world was unloaded during {Methods.ShipControl}.");
            Active.Clear();
        }
    }

    private static void Write(Control c)
    {
        c.Grid.Data.Set(c.Move);
        c.Grid.Data.Set(c.Turn);
    }

    /// <summary>Zeroes both inputs, each even if the other fails. Never throws.</summary>
    private static void Reset(Entity grid)
    {
        try { grid.Data.Set(default(ControlData)); }
        catch (Exception ex) { SE2Core.Log.Write($"Resetting the thrust input failed: {ex.Message}"); }
        try { grid.Data.Set(default(AngularControlData)); }
        catch (Exception ex) { SE2Core.Log.Write($"Resetting the turn input failed: {ex.Message}"); }
    }

    /// <summary>Reasons the ship may not react, or null.</summary>
    private static string? Doubts(Entity grid, Vec3 move, bool turning)
    {
        var doubts = new List<string>();
        if (move != Vec3.Zero && grid.Data.Has<ConnectedToStaticEntity>())
            doubts.Add("It is fixed to something static (landing gear?), which switches its thrust off.");
        if (Thrust(grid) is { } thrust && ShipAxes.WithoutThrust(move, thrust) is { Count: > 0 } missing)
            doubts.Add($"It had no working thrust {string.Join(" or ", missing)}.");
        if (turning && GyroTorque(grid) is not > 0)
            doubts.Add("It had no working gyroscope.");
        return doubts.Count > 0 ? string.Join(' ', doubts) : null;
    }

    // ---------------- ship.stop, ship.dampeners, ship.state ----------------

    public static ShipStopResult Stop(Session server, string selector)
    {
        Entity e = Grid(server, selector).Entity;
        var result = new ShipStopResult { GridId = e.DEntity.ToString(), GridName = World.NameOf(e) };
        lock (Active)
        {
            if (Active.Find(a => a.Grid.DEntity == e.DEntity) is { } c)
            {
                Active.Remove(c);
                int held = c.Held;
                try
                {
                    return result with { WasRunning = true, TicksHeld = held, Motion = Finish(c, stopped: true) };
                }
                catch (Exception ex)
                {
                    Fail(c, ErrorCodes.InternalError, $"Stopped after {held} ticks, but reading the ship failed: {ex.Message}");
                    throw;
                }
            }
        }
        if (TakenSeat(server, e) != null)
            return result with { Motion = Motion(e), Note = "Nothing changed: a pilot is flying it." };
        Reset(e);
        return result with { Motion = Motion(e) };
    }

    public static ShipDampenersResult Dampeners(Session server, string selector, bool? on)
    {
        Entity e = Grid(server, selector).Entity;
        bool change = on is { } wanted && wanted != e.Data.Has<DampeningData>();
        if (change)
            e.Data.ToggleDampeners();
        return new ShipDampenersResult
        {
            GridId = e.DEntity.ToString(),
            GridName = World.NameOf(e),
            Dampeners = DampenerMode(e),
            Changed = change,
        };
    }

    internal static string DampenerMode(Entity grid) => grid.Data.GetDampenerState() switch
    {
        DampenerState.Off => DampenerModes.Off,
        DampenerState.Relative => DampenerModes.Relative,
        _ => DampenerModes.On,
    };

    public static ShipStateResult State(Session server, string selector)
    {
        Entity e = Grid(server, selector).Entity;
        ShipControlProgress? control = null;
        lock (Active)
            if (Active.Find(a => a.Grid.DEntity == e.DEntity) is { } c)
                control = new ShipControlProgress
                {
                    Move = c.Request.Move ?? Vec3.Zero,
                    Rotate = c.Request.Rotate ?? TurnRate.Zero,
                    TicksHeld = c.Held,
                    TicksRequested = c.Request.Ticks,
                };
        Entity? seat = TakenSeat(server, e);
        Entity? pilot = seat == null ? null : World.Find<SeatComponent>(seat)?.Pilot;
        return new ShipStateResult
        {
            GridId = e.DEntity.ToString(),
            GridName = World.NameOf(e),
            Static = IsStatic(e),
            Anchored = e.Data.Has<ConnectedToStaticEntity>(),
            Mass = e.Data.TryGet<RigidBodyMassProperties>(out var mass) && mass.InvMass > 0 && float.IsFinite(mass.Mass) ? mass.Mass : null,
            Motion = Motion(e),
            Dampeners = DampenerMode(e),
            Pilot = seat == null ? null : new ShipPilot
            {
                SeatId = seat.DEntity.ToString(),
                PilotId = pilot?.DEntity.ToString(),
                PilotName = pilot == null ? null : World.NameOf(pilot),
            },
            Thrust = Thrust(e),
            GyroTorque = GyroTorque(e),
            Control = control,
        };
    }

    // ---------------- reading a grid ----------------

    private static CubeGridComponent Grid(Session server, string selector) =>
        World.Find<CubeGridComponent>(World.ResolveOrThrow(server, selector))
            ?? throw new RpcException(ErrorCodes.InvalidParams, $"{selector} is not a grid.");

    private static bool IsStatic(Entity grid) =>
        World.Find<GridPhysicsComponent>(grid) is { } physics && physics.GridMotionType == BodyArgs.Motion.Static;

    /// <summary>The first taken seat on this grid, or null.</summary>
    private static Entity? TakenSeat(Session server, Entity grid)
    {
        foreach (Entity e in server.GetEntitiesOfType<SeatComponent>())
            if (World.Find<SeatComponent>(e) is { Pilot: not null } && ReferenceEquals(World.Find<CubeBlockComponent>(e)?.Grid?.Entity, grid))
                return e;
        return null;
    }

    private static string PilotName(Entity seat) =>
        World.Find<SeatComponent>(seat)?.Pilot is { } pilot ? World.NameOf(pilot) ?? pilot.DEntity.ToString() : "unknown";

    private static ShipMotion Motion(Entity grid)
    {
        if (!grid.Data.TryGet<WorldTransform>(out var wt))
            throw new RpcException(ErrorCodes.NotFound, $"Grid {grid.DEntity} has no position.");
        grid.Data.TryGet<RigidBodyData>(out var body); // zeros without a body
        Vec3 velocity = ToVec3(body.LinearVelocity);
        return new ShipMotion
        {
            Position = World.ToVec3(wt.Position),
            Orientation = new Quat(wt.Orientation.X, wt.Orientation.Y, wt.Orientation.Z, wt.Orientation.W),
            Velocity = velocity,
            LocalVelocity = ToVec3(WorldTransform.TransformDirectionInv(body.LinearVelocity, wt)),
            Speed = velocity.DistanceTo(Vec3.Zero),
            Turn = ShipAxes.FromAngular(ToVec3(WorldTransform.TransformDirectionInv(body.AngularVelocity, wt))),
        };
    }

    private static SixDirections? Thrust(Entity grid) => grid.Data.TryGet<MaxThrustData>(out var max)
        ? ShipAxes.Directions(ToVec3(max.Regular.Positive), ToVec3(max.Regular.Negative)) : null;

    private static double? GyroTorque(Entity grid) => grid.Data.TryGet<MaxTorqueData>(out var max) ? max.MaxTorque : null;

    private static Vec3 ToVec3(Vector3 v) => new(v.X, v.Y, v.Z);
    private static Vector3 ToVector3(Vec3 v) => new((float)v.X, (float)v.Y, (float)v.Z);

    // ---------------- player.sit, player.stand ----------------

    /// <summary>The server's seat and character.</summary>
    private sealed record Seating(Entity Seat, Entity Character);

    public static async Task SitAsync(BlockRef block)
    {
        Seating s = await Dispatch.OnServerTick(() =>
        {
            Session server = RunningServer();
            CubeBlockComponent b = Blocks.Resolve(server, block);
            SeatComponent seat = World.Find<SeatComponent>(b.Entity)
                ?? throw new RpcException(ErrorCodes.InvalidParams, $"{Blocks.TypeNameOf(b)} {b.Entity.DEntity} is not a seat.");
            Entity character = Character(server);
            if (World.Find<SeatableComponent>(character)?.CurrentSeat is { } current)
                throw new RpcException(ErrorCodes.InvalidParams, $"The player already sits in {current.Entity.DEntity}. Call {Methods.PlayerStand} first.");
            if (seat.Pilot != null)
                throw new RpcException(ErrorCodes.InvalidParams, "The seat is taken.");
            if (!seat.CanSeat(character))
                throw new RpcException(ErrorCodes.InvalidParams, $"The seat can't be used now: {(seat.IsFunctional ? "it probably has no power" : "it is damaged or not finished")}.");
            return new Seating(b.Entity, character);
        });
        await RunOnClient(s, "sitting down", async (pilotable, character, lifetime) =>
        {
            await KeenTask.SetLifetime(lifetime); // every Keen async method needs its own
            if (!await pilotable.TryPilotAsync(character))
                throw new RpcException(ErrorCodes.InvalidParams, "The game refused to seat the player (does the player control the character right now?).");
        });
    }

    public static async Task StandAsync()
    {
        Seating s = await Dispatch.OnServerTick(() =>
        {
            Session server = RunningServer();
            Entity character = Character(server);
            ISeat seat = World.Find<SeatableComponent>(character)?.CurrentSeat
                ?? throw new RpcException(ErrorCodes.InvalidParams, "The player is not sitting.");
            return new Seating(seat.Entity, character);
        });
        await RunOnClient(s, "standing up", async (pilotable, _, lifetime) =>
        {
            await KeenTask.SetLifetime(lifetime);
            // The game asserts on an empty seat.
            if (!pilotable.HasPilot || !await pilotable.TryUnpilotAsync())
                throw new RpcException(ErrorCodes.InvalidParams, "The game refused to take the player out of the seat.");
        });
    }

    /// <summary>Seats go through a client-to-server round trip, which needs a running game.</summary>
    private static Session RunningServer()
    {
        if (Sim.Paused)
            throw new RpcException(ErrorCodes.InvalidParams, $"The game is paused, so the player can't sit down or stand up. Call {Methods.SimResume} first.");
        return Sessions.Server ?? throw NoServer();
    }

    private static Entity Character(Session server) => World.ServerLocalCharacter(server)
        ?? throw new RpcException(ErrorCodes.NotFound, "The player has no character (dead or respawning?).");

    private static async Task RunOnClient(Seating s, string what, Func<IPilotable, Entity, object, KeenTask> work)
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await Dispatch.OnClientTick(() =>
        {
            Session client = Sessions.Client ?? throw new RpcException(ErrorCodes.NoWorldLoaded, "No client session.");
            if (Sessions.ClientCopy(s.Seat) is not { } seat || Sessions.ClientCopy(s.Character) is not { } character)
                throw new RpcException(ErrorCodes.NotFound, $"The client does not have that seat yet. If the player is far away from it, call {Methods.PlayerTeleport} first.");
            IPilotable pilotable = World.Find<CockpitControllableComponent>(seat)
                ?? throw new RpcException(ErrorCodes.InvalidParams, "Players can't use that seat.");
            RunKeen(work, pilotable, character, what, client.Lifetime, done).SkipWait();
            return true;
        });
        await Blueprints.WithTimeout(done.Task, what, SeatTimeout);
    }

    private static async KeenTask RunKeen(Func<IPilotable, Entity, object, KeenTask> work, IPilotable pilotable, Entity character, string what, object lifetime, TaskCompletionSource<bool> done)
    {
        try
        {
            await KeenTask.SetLifetime(lifetime);
            await work(pilotable, character, lifetime);
            done.TrySetResult(true);
        }
        catch (Exception ex)
        {
            done.TrySetException(ex is RpcException ? ex : new RpcException(ErrorCodes.InternalError, $"The game failed while {what}: {ex.Message}"));
        }
    }

    private static RpcException NoServer() => new(ErrorCodes.NoWorldLoaded, "No server session.");
}
