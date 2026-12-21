using Keen.Game2.Client.UI.Death;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using SE2Core;

namespace SE2.TestFramework.Agent.Game;

/// <summary>
/// The agent's features. One per RPC method, so a game update that breaks one method switches off
/// only that method (it then answers with ErrorCodes.FeatureUnavailable and the reason), and
/// agent.ping lists every feature's ON/OFF state.
/// </summary>
[FeatureDeclarations]
internal static class Hooks
{
    public static Feature ServerTick = null!, Ping = null!, Entities = null!, Teleport = null!;
    public static Feature EntitiesGet = null!, EntitiesDelete = null!, PlayerGet = null!;
    public static Feature SimState = null!, SimPause = null!, SimResume = null!, SimStep = null!, WaitUntil = null!;
    public static Feature GridsSpawn = null!, BlueprintsList = null!, BlueprintsCreate = null!;
    public static Feature WorldState = null!, WorldList = null!, WorldLoad = null!, WorldCreate = null!, WorldUnload = null!, WorldMode = null!, ModsList = null!;
    public static Feature ModsCheck = null!, GridsCreate = null!;

    public static Feature AutosaveGuard = null!;
    public static Feature GameLog = null!, PluginsList = null!, PluginsPatches = null!, LogMark = null!, LogRead = null!, ErrorsSince = null!;
    public static Feature BlocksList = null!, BlocksGet = null!, BlocksSet = null!, GridsPower = null!;
    public static Feature BlocksTypes = null!, BlocksPlace = null!, BlocksRemove = null!, BlocksDamage = null!, BlocksRepair = null!, GridsVelocity = null!, GridsStatic = null!;
    public static Feature ItemsTypes = null!, InventoryGet = null!, InventoryAdd = null!, InventoryRemove = null!, InventoryMove = null!;
    public static Feature ShipControl = null!, ShipStop = null!, ShipDampeners = null!, ShipState = null!, PlayerSit = null!, PlayerStand = null!;
    public static Feature CharacterGet = null!, CharacterSet = null!, CharacterKill = null!, CharacterJetpack = null!, RespawnScreen = null!, PlayerRespawn = null!;
    public static Feature EnvGravity = null!, EnvRaycast = null!, EnvPlanets = null!, EnvSurface = null!, EnvAir = null!;
    public static Feature EventEntityAdded = null!, EventEntityRemoved = null!, EventBlockDamaged = null!, EventBlockDestroyed = null!, EventPlayerSeated = null!, EventPlayerUnseated = null!;
    public static Feature EventsMark = null!, EventsRead = null!, EventsWait = null!, Screenshot = null!;
    public static Feature RecordStart = null!, RecordStop = null!, RecordState = null!, RecordGet = null!;

    private static int _clientTicks;

    public static void Declare()
    {
        // Public API, so plain typeof/nameof. Scene.Tick(bool doSync) runs every scene's jobs; both
        // the client and the in-process server scene tick it, so the postfix filters by scene.
        ServerTick = Feature.Define("Scene tick dispatch", f =>
            f.Postfix(typeof(Scene), nameof(Scene.Tick), typeof(Hooks), nameof(SceneTickPostfix)));

        Ping = Feature.Define(Protocol.Methods.Ping, _ => { });

        // Reads server-session entities, so it can only run from the server tick.
        Entities = Feature.Define(Protocol.Methods.EntitiesQuery, _ => { }, ServerTick);

        // EntityAdmin.TeleportEntity and the client player controller are public API; the core's
        // compiled-reference check switches this off if a game update changes them.
        // Reads the local player on the client tick.
        Teleport = Feature.Define(Protocol.Methods.PlayerTeleport, _ => { }, ServerTick);

        // M1. All public API (compiled references, checked by the core at startup); see World.cs,
        // Sim.cs, Waits.cs, Blueprints.cs and Worlds.cs for the decompile evidence.
        EntitiesGet = Feature.Define(Protocol.Methods.EntitiesGet, _ => { }, ServerTick);
        EntitiesDelete = Feature.Define(Protocol.Methods.EntitiesDelete, _ => { }, ServerTick);
        PlayerGet = Feature.Define(Protocol.Methods.PlayerGet, _ => { }, ServerTick);
        SimState = Feature.Define(Protocol.Methods.SimState, _ => { }, ServerTick);
        SimPause = Feature.Define(Protocol.Methods.SimPause, _ => { }, ServerTick);
        SimResume = Feature.Define(Protocol.Methods.SimResume, _ => { }, ServerTick);
        SimStep = Feature.Define(Protocol.Methods.SimStep, _ => { }, ServerTick);
        WaitUntil = Feature.Define(Protocol.Methods.WaitUntil, _ => { }, ServerTick);
        GridsSpawn = Feature.Define(Protocol.Methods.GridsSpawn, _ => { }, ServerTick);
        BlueprintsList = Feature.Define(Protocol.Methods.BlueprintsList, _ => { });
        BlueprintsCreate = Feature.Define(Protocol.Methods.BlueprintsCreate, _ => { }, ServerTick);
        WorldState = Feature.Define(Protocol.Methods.WorldState, _ => { });
        WorldList = Feature.Define(Protocol.Methods.WorldList, _ => { });
        // SaveSessionComponent.AutosaveGame (public, Game2.Simulation, 4.1.1.97) runs every autosave,
        // including the startup autosave that copies a content world (scenario) into SaveGames the moment
        // it loads - WorldLoadArgs.EnableAutosave does not stop that one. Skip it for worlds the agent loads.
        AutosaveGuard = Feature.Define("Autosave guard for agent-loaded worlds", f =>
            f.Prefix("Keen.Game2.Simulation.RuntimeSystems.Saves.SaveSessionComponent", "AutosaveGame", typeof(Hooks), nameof(AutosavePrefix)));
        // Loading needs the guard: without it a scenario load would leave a save behind.
        WorldLoad = Feature.Define(Protocol.Methods.WorldLoad, Worlds.NeedTransitionFlag, AutosaveGuard);
        WorldCreate = Feature.Define(Protocol.Methods.WorldCreate, Worlds.NeedTransitionFlag, AutosaveGuard);
        WorldUnload = Feature.Define(Protocol.Methods.WorldUnload, Worlds.NeedTransitionFlag);
        // Public API (see WorldSetup.cs).
        WorldMode = Feature.Define(Protocol.Methods.WorldMode, _ => { }, ServerTick);
        ModsList = Feature.Define(Protocol.Methods.ModsList, _ => { });
        // Mod checks (see ModDefinitions.cs, Building.NewGrid.cs).
        ModsCheck = Feature.Define(Protocol.Methods.ModsCheck, _ => { }, ServerTick);
        GridsCreate = Feature.Define(Protocol.Methods.GridsCreate, _ => { }, ServerTick);

        // M2. Exceptions and failed assertions reach the game log as plain lines (see PluginMonitor).
        GameLog = Feature.Define("Game log capture", f =>
            f.Postfix(typeof(Keen.VRage.Library.Diagnostics.Log), "WriteLine", typeof(PluginMonitor), nameof(PluginMonitor.OnPlainLine), args: [typeof(string)]));
        PluginsList = Feature.Define(Protocol.Methods.PluginsList, _ => { });
        PluginsPatches = Feature.Define(Protocol.Methods.PluginsPatches, _ => { });
        LogMark = Feature.Define(Protocol.Methods.LogMark, _ => { });
        LogRead = Feature.Define(Protocol.Methods.LogRead, _ => { });
        ErrorsSince = Feature.Define(Protocol.Methods.ErrorsSince, _ => { });
        // Nothing of the game at all (see Recorder.cs).
        RecordStart = Feature.Define(Protocol.Methods.RecordStart, _ => { });
        RecordStop = Feature.Define(Protocol.Methods.RecordStop, _ => { });
        RecordState = Feature.Define(Protocol.Methods.RecordState, _ => { });
        RecordGet = Feature.Define(Protocol.Methods.RecordGet, _ => { });

        // M3. Public API, read and written on the server tick (see Blocks.cs).
        BlocksList = Feature.Define(Protocol.Methods.BlocksList, _ => { }, ServerTick);
        BlocksGet = Feature.Define(Protocol.Methods.BlocksGet, _ => { }, ServerTick);
        BlocksSet = Feature.Define(Protocol.Methods.BlocksSet, _ => { }, ServerTick);
        GridsPower = Feature.Define(Protocol.Methods.GridsPower, _ => { }, ServerTick);
        // Building and damage, grid motion (see Building.cs).
        BlocksTypes = Feature.Define(Protocol.Methods.BlocksTypes, _ => { }, ServerTick);
        BlocksPlace = Feature.Define(Protocol.Methods.BlocksPlace, _ => { }, ServerTick);
        BlocksRemove = Feature.Define(Protocol.Methods.BlocksRemove, _ => { }, ServerTick);
        BlocksDamage = Feature.Define(Protocol.Methods.BlocksDamage, _ => { }, ServerTick);
        BlocksRepair = Feature.Define(Protocol.Methods.BlocksRepair, _ => { }, ServerTick);
        GridsVelocity = Feature.Define(Protocol.Methods.GridsVelocity, _ => { }, ServerTick);
        GridsStatic = Feature.Define(Protocol.Methods.GridsStatic, _ => { }, ServerTick);
        // The same for items and inventories (see Inventories.cs).
        ItemsTypes = Feature.Define(Protocol.Methods.ItemsTypes, _ => { }, ServerTick);
        InventoryGet = Feature.Define(Protocol.Methods.InventoryGet, _ => { }, ServerTick);
        InventoryAdd = Feature.Define(Protocol.Methods.InventoryAdd, _ => { }, ServerTick);
        InventoryRemove = Feature.Define(Protocol.Methods.InventoryRemove, _ => { }, ServerTick);
        InventoryMove = Feature.Define(Protocol.Methods.InventoryMove, _ => { }, ServerTick);
        // Flying and seats (see Ships.cs).
        ShipControl = Feature.Define(Protocol.Methods.ShipControl, _ => { }, ServerTick);
        ShipStop = Feature.Define(Protocol.Methods.ShipStop, _ => { }, ServerTick);
        ShipDampeners = Feature.Define(Protocol.Methods.ShipDampeners, _ => { }, ServerTick);
        ShipState = Feature.Define(Protocol.Methods.ShipState, _ => { }, ServerTick);
        PlayerSit = Feature.Define(Protocol.Methods.PlayerSit, _ => { }, ServerTick);
        PlayerStand = Feature.Define(Protocol.Methods.PlayerStand, _ => { }, ServerTick);
        // Characters (see Characters.cs).
        CharacterGet = Feature.Define(Protocol.Methods.CharacterGet, _ => { }, ServerTick);
        CharacterSet = Feature.Define(Protocol.Methods.CharacterSet, _ => { }, ServerTick);
        CharacterKill = Feature.Define(Protocol.Methods.CharacterKill, _ => { }, ServerTick);
        CharacterJetpack = Feature.Define(Protocol.Methods.CharacterJetpack, _ => { }, ServerTick);
        // Only remembers the open screen: with a respawn point to choose, the game waits there for a click.
        RespawnScreen = Feature.Define("Respawn screen", f =>
            f.Postfix(typeof(RespawnScreenViewModel), ".ctor", typeof(Characters), nameof(Characters.OnRespawnScreen)));
        PlayerRespawn = Feature.Define(Protocol.Methods.PlayerRespawn, _ => { }, ServerTick, RespawnScreen);
        // Surroundings: they only read (see Surroundings.cs).
        EnvGravity = Feature.Define(Protocol.Methods.EnvGravity, _ => { }, ServerTick);
        EnvRaycast = Feature.Define(Protocol.Methods.EnvRaycast, _ => { }, ServerTick);
        EnvPlanets = Feature.Define(Protocol.Methods.EnvPlanets, _ => { }, ServerTick);
        EnvSurface = Feature.Define(Protocol.Methods.EnvSurface, _ => { }, ServerTick);
        EnvAir = Feature.Define(Protocol.Methods.EnvAir, _ => { }, ServerTick);
        // One feature per event type (see Events.cs), so one broken hook leaves the others on.
        EventEntityAdded = Feature.Define("Event entity.added", f =>
        {
            f.Prefix(typeof(Session), nameof(Session.AddEntityBundleToScene), typeof(Events), nameof(Events.BeforeAdd));
            f.Postfix(typeof(Session), nameof(Session.AddEntityBundleToScene), typeof(Events), nameof(Events.AfterAdd));
        });
        EventEntityRemoved = Feature.Define("Event entity.removed", f =>
            f.Prefix(typeof(Session), nameof(Session.RemoveEntityFromScene), typeof(Events), nameof(Events.BeforeRemove), args: [typeof(Entity)]));
        EventBlockDamaged = Feature.Define("Event block.damaged", f =>
            f.Postfix(typeof(CubeBlockComponent), nameof(CubeBlockComponent.DealDamage), typeof(Events), nameof(Events.AfterDamage)));
        EventBlockDestroyed = Feature.Define("Event block.destroyed", f =>
            f.Prefix(typeof(CubeBlockComponent.CubeBlockDestroyer), nameof(CubeBlockComponent.CubeBlockDestroyer.Destroy), typeof(Events), nameof(Events.BeforeDestroy)));
        EventPlayerSeated = Feature.Define("Event player.seated", f =>
            f.Postfix(typeof(SeatComponent), "SetPilotInternal", typeof(Events), nameof(Events.AfterSeated)));
        EventPlayerUnseated = Feature.Define("Event player.unseated", f =>
            f.Prefix(typeof(SeatComponent), "UnsetPilotInternal", typeof(Events), nameof(Events.BeforeUnseated)));
        EventsMark = Feature.Define(Protocol.Methods.EventsMark, _ => { });
        EventsRead = Feature.Define(Protocol.Methods.EventsRead, _ => { });
        EventsWait = Feature.Define(Protocol.Methods.EventsWait, _ => { });
        // Public API, asked for on the client tick (see Screenshots.cs).
        Screenshot = Feature.Define(Protocol.Methods.Screenshot, _ => { }, ServerTick);
    }

    /// <summary>Which hook feeds which event type.</summary>
    public static (string Type, Feature Hook)[] EventHooks() =>
    [
        (Protocol.EventTypes.EntityAdded, EventEntityAdded),
        (Protocol.EventTypes.EntityRemoved, EventEntityRemoved),
        (Protocol.EventTypes.BlockDamaged, EventBlockDamaged),
        (Protocol.EventTypes.BlockDestroyed, EventBlockDestroyed),
        (Protocol.EventTypes.PlayerSeated, EventPlayerSeated),
        (Protocol.EventTypes.PlayerUnseated, EventPlayerUnseated),
    ];

    /// <summary>Prefix on SaveSessionComponent.AutosaveGame: skips it only while the agent's own world is up.</summary>
    private static bool AutosavePrefix()
    {
        if (!Worlds.SuppressAutosave)
            return true;
        Log.Write("Autosave skipped (world loaded by the agent).");
        return false;
    }

    /// <summary>Postfix on Scene.Tick: runs queued RPC work on the server or client scene's own thread.</summary>
    private static void SceneTickPostfix(Scene __instance)
    {
        if (Sessions.Server is { } server && ReferenceEquals(__instance, server.Scene))
        {
            Sim.OnServerTick(server);
            Ships.OnServerTick(server);
            Waits.Evaluate(server);
            Dispatch.DrainServer();
        }
        else if (Sessions.Client is { } client && ReferenceEquals(__instance, client.Scene))
        {
            // The local player as the client sees it (identity, name), for server-side lookups.
            if (++_clientTicks % 30 == 1)
                World.RefreshClientPlayer();
            Dispatch.DrainClient();
        }
    }

    /// <summary>Engine thread, 1 Hz (called by the plugin's pump).</summary>
    public static void Tick()
    {
        PluginMonitor.WatchGameLog();
        bool hadWorld = Sessions.WorldLoaded;
        object? before = Sessions.World;
        Sessions.Refresh();
        // The player can go from one world straight into another, without a look at the menu in between.
        var (gone, came) = WorldOwnership.Change(hadWorld, before, Sessions.WorldLoaded, Sessions.World);
        if (gone)
        {
            Log.Write("World unloaded.");
            Dispatch.FailPendingSceneWork();
            Sim.Reset();
            Waits.FailAll();
            Ships.FailAll();
            Characters.Reset();
            Events.OnWorldUnloaded();
            World.ClearClientPlayer();
            Worlds.OnWorldUnloaded();
        }
        if (came)
        {
            Log.Write("World loaded.");
            Worlds.OnWorldLoaded();
        }
        Worlds.CheckBootWorld();
    }
}
