using System.ComponentModel;
using ModelContextProtocol.Server;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Mcp.Tools;

public enum WaitKind { Exists, Gone, Near, Slow, Fast }

/// <summary>Finding entities, waiting for them, and whole grids.</summary>
internal sealed class EntityTools(GameSession game)
{
    [McpServerTool(Name = "entities_query", ReadOnly = true)]
    [Description("Lists entities in the world: grids, characters, planets, floating objects.")]
    public async Task<string> Query(
        [Description("Part of the type (CubeGrid, Character, Voxel, Encounter...) or component:<Name>")] string? type = null,
        [Description("Only what this selector matches. Not with type or near")] string? selector = null,
        [Description("Only within radius of this point \"x,y,z\"")] string? near = null,
        [Description("Metres, goes with near")] double? radius = null,
        [Description("Include component names")] bool components = false,
        [Description("Include blocks (blocks_list is better for one grid)")] bool children = false,
        [Description(Args.Limit)] int limit = 50,
        CancellationToken ct = default)
    {
        if ((near == null) != (radius == null))
            throw new ToolException("near and radius go together.");
        if (selector != null && (type != null || near != null))
            throw new ToolException("Give a selector, or type and near, not both.");
        var query = new EntitiesQueryParams
        {
            TypeContains = type,
            Selector = Args.OptionalSelector(selector),
            Near = Args.Vector(near, "near"),
            Radius = radius,
            Limit = Args.Limited(limit),
            IncludeComponents = components,
            IncludeChildren = children,
        };
        using var client = game.Connect();
        var r = await client.QueryEntitiesAsync(query, ct);
        string? more = Reply.More(r.Entities.Count, r.TotalMatched);
        return Reply.Json(r, r.Truncated ? $"{more} The scan ran out of time, so entities are missing. Narrow the search.".TrimStart() : more);
    }

    [McpServerTool(Name = "entity_get", ReadOnly = true)]
    [Description("One entity: position, orientation, velocity (m/s).")]
    public async Task<string> Get(
        [Description("id:45:1, name:Blue Ship or player:local")] string selector,
        [Description("Include component names")] bool components = false,
        CancellationToken ct = default)
    {
        using var client = game.Connect();
        return Reply.Json(await client.GetEntityAsync(selector, components, ct));
    }

    [McpServerTool(Name = "wait_until", ReadOnly = true)]
    [Description("Waits until an entity exists, is gone, is near a point, or is slow or fast enough. If time runs out, the result says met: false.")]
    public async Task<string> Wait(
        [Description("near needs point and radius, slow and fast need speed")] WaitKind condition,
        [Description("Entity selector")] string entity,
        [Description("near: \"x,y,z\"")] string? point = null,
        [Description("near: metres")] double? radius = null,
        [Description("slow: highest, fast: lowest speed in m/s")] double? speed = null,
        [Description("How long to wait (default 10, at most 600)")] double timeoutSeconds = 10,
        CancellationToken ct = default)
    {
        var wait = new WaitCondition
        {
            Kind = condition.ToString().ToLowerInvariant(),
            Entity = Args.Selector(entity),
            Point = Args.Vector(point, "point"),
            Radius = radius,
            MaxSpeed = condition == WaitKind.Slow ? speed ?? throw new ToolException("slow needs speed.") : null,
            MinSpeed = condition == WaitKind.Fast ? speed ?? throw new ToolException("fast needs speed.") : null,
        };
        int timeout = Args.Milliseconds(timeoutSeconds, "timeoutSeconds");
        using var client = game.Connect();
        return Reply.Json(await client.WaitUntilAsync(wait, timeout, ct));
    }

    [McpServerTool(Name = "grid_spawn", Destructive = false)]
    [ChangesWorld]
    [Description("Pastes a blueprint as new, fully built grids, or makes a grid of one block. No collision check: pick a free place.")]
    public async Task<string> Spawn(
        [Description("World position \"x,y,z\"")] string position,
        [Description("Blueprint key or name from catalog")] string? blueprint = null,
        [Description("Or a block type from catalog")] string? block = null,
        [Description("Name for the new grid, handy as a selector")] string? name = null,
        CancellationToken ct = default)
    {
        if ((blueprint == null) == (block == null))
            throw new ToolException("Give a blueprint or a block.");
        if (block != null)
        {
            using var c = game.Connect();
            return Reply.Json(await c.CreateGridAsync(new GridCreateParams { Block = block, Position = Args.Vector(position, "position")!, Name = name }, ct));
        }
        var spawn = new SpawnParams { Blueprint = blueprint!, Position = Args.Vector(position, "position")!, Name = name };
        using var client = game.Connect();
        return Reply.Json(await client.SpawnGridAsync(spawn, ct));
    }

    [McpServerTool(Name = "grid_delete", Destructive = true)]
    [ChangesWorld]
    [Description("Deletes a grid and the grids attached to it.")]
    public async Task<string> Delete([Description(Args.Grid)] string grid, CancellationToken ct)
    {
        using var client = game.Connect();
        return Reply.Json(await client.DeleteEntityAsync(grid, ct));
    }

    [McpServerTool(Name = "blueprint_create", Destructive = false)]
    [Description("Saves a grid as a new blueprint on the user's PC.")]
    public async Task<string> CreateBlueprint(
        [Description(Args.Grid)] string grid,
        [Description("Name for the blueprint")] string name,
        CancellationToken ct)
    {
        using var client = game.Connect();
        return Reply.Json(await client.CreateBlueprintAsync(grid, name, ct));
    }
}
