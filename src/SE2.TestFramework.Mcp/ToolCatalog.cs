using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Extensions.AI;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using SE2.TestFramework.Mcp.Tools;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Mcp;

/// <summary>Every tool of the server.</summary>
internal static class ToolCatalog
{
    private static readonly JsonSerializerOptions Arguments = ArgumentOptions();

    /// <summary>The tool that calls each agent method. The agent's errors name methods, but the model only knows tools.</summary>
    public static readonly IReadOnlyDictionary<string, string> ToolOfMethod = new Dictionary<string, string>
    {
        [Methods.Ping] = "game_status",
        [Methods.WorldState] = "game_status",
        [Methods.WorldList] = "catalog",
        [Methods.ModsList] = "catalog",
        [Methods.ModsCheck] = "mod_check",
        [Methods.BlueprintsList] = "catalog",
        [Methods.BlocksTypes] = "catalog",
        [Methods.ItemsTypes] = "catalog",
        [Methods.WorldLoad] = "world_load",
        [Methods.WorldCreate] = "world_load",
        [Methods.WorldMode] = "world_mode",
        [Methods.WorldUnload] = "world_unload",
        [Methods.SimState] = "sim",
        [Methods.SimPause] = "sim",
        [Methods.SimResume] = "sim",
        [Methods.SimStep] = "sim",
        [Methods.WaitUntil] = "wait_until",
        [Methods.EntitiesQuery] = "entities_query",
        [Methods.EntitiesGet] = "entity_get",
        [Methods.EntitiesDelete] = "grid_delete",
        [Methods.BlueprintsCreate] = "blueprint_create",
        [Methods.GridsSpawn] = "grid_spawn",
        [Methods.GridsCreate] = "grid_spawn",
        [Methods.PlayerGet] = "player_get",
        [Methods.PlayerTeleport] = "player_teleport",
        [Methods.PlayerSit] = "player_seat",
        [Methods.PlayerStand] = "player_seat",
        [Methods.PlayerRespawn] = "player_respawn",
        [Methods.CharacterGet] = "character_get",
        [Methods.CharacterSet] = "character_set",
        [Methods.CharacterJetpack] = "character_set",
        [Methods.CharacterKill] = "character_kill",
        [Methods.BlocksList] = "blocks_list",
        [Methods.BlocksGet] = "block_get",
        [Methods.BlocksSet] = "block_set",
        [Methods.BlocksPlace] = "block_place",
        [Methods.BlocksRemove] = "block_remove",
        [Methods.BlocksDamage] = "block_health",
        [Methods.BlocksRepair] = "block_health",
        [Methods.InventoryGet] = "inventory_get",
        [Methods.InventoryAdd] = "inventory_change",
        [Methods.InventoryRemove] = "inventory_change",
        [Methods.InventoryMove] = "inventory_change",
        [Methods.ShipState] = "ship_get",
        [Methods.ShipControl] = "ship_control",
        [Methods.ShipStop] = "ship_stop",
        [Methods.ShipDampeners] = "grid_switch",
        [Methods.GridsPower] = "grid_switch",
        [Methods.GridsStatic] = "grid_switch",
        [Methods.GridsVelocity] = "grid_velocity",
        [Methods.EnvGravity] = "env_get",
        [Methods.EnvSurface] = "env_get",
        [Methods.EnvAir] = "env_get",
        [Methods.EnvPlanets] = "env_get",
        [Methods.EnvRaycast] = "env_ray",
        [Methods.EventsMark] = "mark",
        [Methods.LogMark] = "mark",
        [Methods.EventsRead] = "events_read",
        [Methods.EventsWait] = "events_wait",
        [Methods.LogRead] = "log_read",
        [Methods.ErrorsSince] = "errors_get",
        [Methods.Screenshot] = "screenshot",
        [Methods.PluginsList] = "plugins_list",
        [Methods.PluginsPatches] = "plugin_patches",
        [Methods.RecordStart] = "record",
        [Methods.RecordStop] = "record",
        [Methods.RecordState] = "record",
        [Methods.RecordGet] = "record_export",
    };

    /// <summary>The tools that change the running game, by name.</summary>
    public static readonly IReadOnlyDictionary<string, ChangesWorldAttribute> ChangesWorld = typeof(ToolCatalog).Assembly.GetTypes()
        .SelectMany(t => t.GetMethods())
        .Select(m => (Tool: m.GetCustomAttribute<McpServerToolAttribute>(), Changes: m.GetCustomAttribute<ChangesWorldAttribute>()))
        .Where(m => m.Tool != null && m.Changes != null)
        .ToDictionary(m => m.Tool!.Name!, m => m.Changes!);

    public static List<McpServerTool> Create(GameSession game)
    {
        object[] groups =
        [
            new GameTools(game), new WorldTools(game), new EntityTools(game), new PlayerTools(game), new BlockTools(game),
            new InventoryTools(game), new ShipTools(game), new EnvironmentTools(game), new LogTools(game), new RecordTools(game), new ModTools(game),
        ];
        var tools = new List<McpServerTool>();
        foreach (object group in groups)
            foreach (MethodInfo method in group.GetType().GetMethods().Where(m => m.IsDefined(typeof(McpServerToolAttribute))))
                tools.Add(Create(method, group));
        return tools;
    }

    private static McpServerTool Create(MethodInfo method, object group)
    {
        var tool = McpServerTool.Create(method, group, new McpServerToolCreateOptions
        {
            SerializerOptions = Arguments,
            SchemaCreateOptions = new AIJsonSchemaCreateOptions { TransformSchemaNode = Shorten },
        });
        // The default would be true. All of them only reach the one game on this computer.
        tool.ProtocolTool.Annotations!.OpenWorldHint = false;
        return tool;
    }

    private static JsonSerializerOptions ArgumentOptions()
    {
        var options = new JsonSerializerOptions(McpJsonUtilities.DefaultOptions);
        // First, or the package's own enum converter wins.
        options.Converters.Insert(0, new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        return options;
    }

    /// <summary>
    /// Optional parameters come out as "type": ["string", "null"], "default": null. Not being required says the same,
    /// and every tool's schema costs the model's context.
    /// </summary>
    private static JsonNode Shorten(AIJsonSchemaCreateContext context, JsonNode node)
    {
        if (node is not JsonObject o)
            return node;
        if (o.TryGetPropertyValue("default", out JsonNode? value) && value is null)
            o.Remove("default");
        if (o["type"] is JsonArray types && types.Select(t => (string?)t).Where(t => t != "null").ToList() is [var only])
            o["type"] = only;
        if (o["enum"] is JsonArray names)
            for (int i = names.Count - 1; i >= 0; i--)
                if (names[i] is null)
                    names.RemoveAt(i);
        return node;
    }
}
