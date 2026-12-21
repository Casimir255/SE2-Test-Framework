using System.ComponentModel;
using ModelContextProtocol.Server;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Mcp.Tools;

public enum EnvironmentKind { Gravity, Surface, Air, Planets }

/// <summary>What is around: gravity, terrain, air, and what a ray hits.</summary>
internal sealed class EnvironmentTools(GameSession game)
{
    [McpServerTool(Name = "env_get", ReadOnly = true)]
    [Description("Gravity (m/s2), surface (altitude above the nearest planet's terrain as generated), air density, or all planets with center and radius.")]
    public async Task<string> Get(
        [Description("air takes no point, planets takes no place at all")] EnvironmentKind kind,
        [Description("At this entity (default: the local player)")] string? entity = null,
        [Description("Or at this point \"x,y,z\"")] string? point = null,
        CancellationToken ct = default)
    {
        if (kind == EnvironmentKind.Planets && (entity ?? point) != null)
            throw new ToolException("planets takes no entity or point.");
        if (kind == EnvironmentKind.Air && point != null)
            throw new ToolException("The game has no air density for a point: give an entity.");
        var place = new EnvPlaceParams { Entity = Args.OptionalSelector(entity), Point = Args.Vector(point, "point") };
        using var client = game.Connect();
        return kind switch
        {
            EnvironmentKind.Gravity => Reply.Json(await client.GetGravityAsync(place, ct)),
            EnvironmentKind.Surface => Reply.Json(await client.GetSurfaceAsync(place, ct)),
            EnvironmentKind.Air => Reply.Json(await client.GetAirAsync(entity, ct)),
            _ => Reply.Json(await client.ListPlanetsAsync(ct)),
        };
    }

    [McpServerTool(Name = "env_ray", ReadOnly = true)]
    [Description("What a ray hits first. The entity it starts from is ignored. Terrain can only be hit near a player or grid.")]
    public async Task<string> Ray(
        [Description("Start at this entity (default: the local player)")] string? fromEntity = null,
        [Description("Or at this point \"x,y,z\"")] string? fromPoint = null,
        [Description("Aim at this entity")] string? toEntity = null,
        [Description("Or at this point \"x,y,z\"")] string? toPoint = null,
        [Description("Or along this vector \"x,y,z\", world axes")] string? direction = null,
        [Description("Metres, at most 10000 (default: to the target, or 1000 with direction)")] double? length = null,
        [Description("Selectors of entities the ray goes through")] string[]? ignore = null,
        CancellationToken ct = default)
    {
        var ray = new EnvRaycastParams
        {
            FromEntity = Args.OptionalSelector(fromEntity),
            FromPoint = Args.Vector(fromPoint, "fromPoint"),
            ToEntity = Args.OptionalSelector(toEntity),
            ToPoint = Args.Vector(toPoint, "toPoint"),
            Direction = Args.Vector(direction, "direction"),
            Length = length,
            Ignore = ignore is { Length: > 0 } ? [.. ignore.Select(Args.Selector)] : null,
        };
        using var client = game.Connect();
        return Reply.Json(await client.RaycastAsync(ray, ct));
    }
}
