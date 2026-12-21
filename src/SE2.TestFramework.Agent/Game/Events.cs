using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using SE2.TestFramework.Protocol;
using SE2Core;

namespace SE2.TestFramework.Agent.Game;

/// <summary>
/// Hooks that write to the event buffer. They run inside the game's own calls: check the session first,
/// copy plain data, never throw. Verified against 4.1.1.97 by decompile:
///   Session.AddEntityBundleToScene(ReadOnlySpan) is behind every add. Children in the hierarchy are added
///   below it without another call. The same entity can come twice, so look whether it is in the scene first.
///   Session.RemoveEntityFromScene(Entity) runs once per child too, and again when the entity is closed.
///   CubeBlockDestroyer.Destroy: every way a block breaks ends here (also breakable blocks, through
///   OnSetIntegritySignal). An exploding block calls it a second time from inside the first.
///   SeatComponent.SetPilotInternal / UnsetPilotInternal run on both sessions; the latter clears Pilot.
/// </summary>
internal static class Events
{
    private const int MaxRemembered = 20_000;

    public static readonly EventBuffer Buffer = new();

    private static readonly HashSet<DEntity> Destroyed = new(); // lock it

    // ---------------- entities ----------------

    /// <summary>Prefix. State: the bundle really enters the scene now.</summary>
    public static void BeforeAdd(Session __instance, ReadOnlySpan<Entity> entities, out bool __state)
    {
        __state = false;
        try { __state = IsWatched(__instance) && entities.Length > 0 && !__instance.IsEntityInScene(entities[0]); }
        catch (Exception ex) { Failed(Hooks.EventEntityAdded, ex); }
    }

    /// <summary>Postfix: names and components are ready by now.</summary>
    public static void AfterAdd(ReadOnlySpan<Entity> entities, bool __state)
    {
        if (!__state)
            return;
        try
        {
            foreach (Entity e in entities)
                RecordEntity(EventTypes.EntityAdded, e);
        }
        catch (Exception ex) { Failed(Hooks.EventEntityAdded, ex); }
    }

    /// <summary>Prefix: the entity is still whole.</summary>
    public static void BeforeRemove(Session __instance, Entity entity)
    {
        try
        {
            if (IsWatched(__instance) && __instance.IsEntityInScene(entity))
                RecordEntity(EventTypes.EntityRemoved, entity);
        }
        catch (Exception ex) { Failed(Hooks.EventEntityRemoved, ex); }
    }

    private static void RecordEntity(string type, Entity e)
    {
        // Blocks, and whatever else hangs on something, have a parent. A grid counts even then.
        if (World.Find<CubeBlockComponent>(e) != null || (e.Data.Has<EntityParentData>() && !World.IsGrid(e)))
            return;
        Buffer.Add(new GameEvent
        {
            Type = type,
            Tick = Sim.Ticks,
            EntityId = e.DEntity.ToString(),
            Kind = AgentMethods.Classify(AgentMethods.ComponentNames(e)),
            Name = World.NameOf(e),
        });
    }

    // ---------------- blocks ----------------

    /// <summary>Postfix on CubeBlockComponent.DealDamage.</summary>
    public static void AfterDamage(CubeBlockComponent __instance, BlockDamageInfo damageInfo)
    {
        try
        {
            if (damageInfo.AbsoluteDamage > 0 && IsWatched(__instance.Entity))
                Buffer.Add(BlockEvent(EventTypes.BlockDamaged, __instance) with { Amount = damageInfo.AbsoluteDamage, Health = __instance.HealthIntegrity });
        }
        catch (Exception ex) { Failed(Hooks.EventBlockDamaged, ex); }
    }

    /// <summary>Prefix: afterwards the block is off its grid.</summary>
    public static void BeforeDestroy(CubeBlockComponent cubeBlockComponent)
    {
        try
        {
            if (!IsWatched(cubeBlockComponent.Entity))
                return;
            lock (Destroyed)
            {
                if (Destroyed.Count >= MaxRemembered)
                    Destroyed.Clear();
                if (!Destroyed.Add(cubeBlockComponent.Entity.DEntity))
                    return;
            }
            Buffer.Add(BlockEvent(EventTypes.BlockDestroyed, cubeBlockComponent));
        }
        catch (Exception ex) { Failed(Hooks.EventBlockDestroyed, ex); }
    }

    private static GameEvent BlockEvent(string type, CubeBlockComponent b)
    {
        Vector3I cell = b.GetFirstOccupiedCell();
        CubeGridComponent? grid = b.Grid;
        return new GameEvent
        {
            Type = type,
            Tick = Sim.Ticks,
            EntityId = b.Entity.DEntity.ToString(),
            Kind = b.Definition.DebugNameShort,
            Name = (b as FunctionalBlockComponent)?.DisplayName.ToString().Plain(),
            GridId = grid?.Entity.DEntity.ToString(),
            GridName = grid?.DisplayName.ToString().Plain(),
            Cell = [cell.X, cell.Y, cell.Z],
        };
    }

    // ---------------- seats ----------------

    /// <summary>Postfix on SeatComponent.SetPilotInternal.</summary>
    public static void AfterSeated(SeatComponent __instance, Entity pilot)
    {
        try { RecordSeat(EventTypes.PlayerSeated, __instance, pilot); }
        catch (Exception ex) { Failed(Hooks.EventPlayerSeated, ex); }
    }

    /// <summary>Prefix on SeatComponent.UnsetPilotInternal.</summary>
    public static void BeforeUnseated(SeatComponent __instance)
    {
        try { RecordSeat(EventTypes.PlayerUnseated, __instance, __instance.Pilot); }
        catch (Exception ex) { Failed(Hooks.EventPlayerUnseated, ex); }
    }

    private static void RecordSeat(string type, SeatComponent seat, Entity? pilot)
    {
        if (pilot == null || !IsWatched(seat.Entity))
            return;
        var block = World.Find<CubeBlockComponent>(seat.Entity);
        GameEvent e = block != null ? BlockEvent(type, block) : new GameEvent { Type = type, Tick = Sim.Ticks };
        Buffer.Add(e with
        {
            EntityId = pilot.DEntity.ToString(),
            Kind = AgentMethods.Classify(AgentMethods.ComponentNames(pilot)),
            Name = World.NameOf(pilot),
            SeatId = seat.Entity.DEntity.ToString(),
        });
    }

    // ---------------- shared ----------------

    /// <summary>The server's world, and not while it is torn down (that removes everything).</summary>
    private static bool IsWatched(Session session) => ReferenceEquals(session, Sessions.Server) && !session.IsUnloading;

    private static bool IsWatched(Entity entity) =>
        Sessions.Server is { IsUnloading: false } server && ReferenceEquals(entity.Scene, server.Scene);

    /// <summary>Counts against the hook's own feature, which switches off after a few errors.</summary>
    private static void Failed(Feature hook, Exception ex) =>
        hook.Run(() => throw new InvalidOperationException($"event hook failed: {ex}", ex));

    /// <summary>The asked types whose hook is off, and why. Null when all are watched.</summary>
    public static string? Unwatched(string? type)
    {
        var off = Hooks.EventHooks().Where(h => EventTypes.Matches(type, h.Type) && !h.Hook.On).ToList();
        return off.Count == 0 ? null
            : $"The agent can't watch {string.Join(", ", off.Select(h => $"{h.Type} ({h.Hook.OffReason})"))} on this build.";
    }

    public static bool WatchesAny(string? type) => Hooks.EventHooks().Any(h => EventTypes.Matches(type, h.Type) && h.Hook.On);

    /// <summary>Waits end with an error; the events stay readable.</summary>
    public static void OnWorldUnloaded()
    {
        Buffer.FailWaiters(new RpcException(ErrorCodes.NoWorldLoaded, "The world was unloaded while waiting."));
        lock (Destroyed)
            Destroyed.Clear();
    }
}
