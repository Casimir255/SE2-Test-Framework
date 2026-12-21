namespace SE2.TestFramework.Protocol;

/// <summary>RPC method names. The agent and clients both use these constants.</summary>
public static class Methods
{
    public const string Ping = "agent.ping";

    public const string EntitiesQuery = "entities.query";
    public const string EntitiesGet = "entities.get";
    public const string EntitiesDelete = "entities.delete";

    public const string PlayerGet = "player.get";
    public const string PlayerTeleport = "player.teleport";

    public const string SimState = "sim.state";
    public const string SimPause = "sim.pause";
    public const string SimResume = "sim.resume";
    public const string SimStep = "sim.step";

    public const string WaitUntil = "wait.until";

    public const string GridsSpawn = "grids.spawn";
    public const string GridsCreate = "grids.create";
    public const string BlueprintsList = "blueprints.list";
    public const string BlueprintsCreate = "blueprints.create";

    public const string WorldState = "world.state";
    public const string WorldList = "world.list";
    public const string WorldLoad = "world.load";
    public const string WorldCreate = "world.create";
    public const string WorldUnload = "world.unload";
    public const string WorldMode = "world.mode";

    public const string ModsList = "mods.list";
    public const string ModsCheck = "mods.check";

    public const string PluginsList = "plugins.list";
    public const string PluginsPatches = "plugins.patches";
    public const string LogMark = "log.mark";
    public const string LogRead = "log.read";
    public const string ErrorsSince = "errors.since";

    public const string BlocksList = "blocks.list";
    public const string BlocksGet = "blocks.get";
    public const string BlocksSet = "blocks.set";
    public const string GridsPower = "grids.power";
    public const string BlocksTypes = "blocks.types";
    public const string BlocksPlace = "blocks.place";
    public const string BlocksRemove = "blocks.remove";
    public const string BlocksDamage = "blocks.damage";
    public const string BlocksRepair = "blocks.repair";
    public const string GridsVelocity = "grids.velocity";
    public const string GridsStatic = "grids.static";

    public const string ItemsTypes = "items.types";
    public const string InventoryGet = "inventory.get";
    public const string InventoryAdd = "inventory.add";
    public const string InventoryRemove = "inventory.remove";
    public const string InventoryMove = "inventory.move";

    public const string ShipControl = "ship.control";
    public const string ShipStop = "ship.stop";
    public const string ShipDampeners = "ship.dampeners";
    public const string ShipState = "ship.state";
    public const string PlayerSit = "player.sit";
    public const string PlayerStand = "player.stand";

    public const string CharacterGet = "character.get";
    public const string CharacterSet = "character.set";
    public const string CharacterKill = "character.kill";
    public const string CharacterJetpack = "character.jetpack";
    public const string PlayerRespawn = "player.respawn";

    public const string EnvGravity = "env.gravity";
    public const string EnvRaycast = "env.raycast";
    public const string EnvPlanets = "env.planets";
    public const string EnvSurface = "env.surface";
    public const string EnvAir = "env.air";

    public const string EventsMark = "events.mark";
    public const string EventsRead = "events.read";
    public const string EventsWait = "events.wait";
    public const string Screenshot = "screenshot";

    public const string RecordStart = "record.start";
    public const string RecordStop = "record.stop";
    public const string RecordState = "record.state";
    public const string RecordGet = "record.get";
}

/// <summary>Version of this wire protocol; bumped on breaking changes.</summary>
public static class ProtocolInfo
{
    public const string Version = "0.4.0";
    public const int DefaultPort = 27080;
    /// <summary>Ports tried after <see cref="DefaultPort"/> when it is taken.</summary>
    public const int PortAttempts = 10;
    public const string RpcPath = "/rpc";
}
