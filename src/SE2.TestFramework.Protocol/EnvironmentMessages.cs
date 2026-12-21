namespace SE2.TestFramework.Protocol;

// ---- env.gravity, env.surface ----

/// <summary>A place: a point, or an entity's position. Leave both out for the local player.</summary>
public sealed record EnvPlaceParams
{
    /// <summary>World metres.</summary>
    public Vec3? Point { get; init; }
    /// <summary>Selector.</summary>
    public string? Entity { get; init; }

    public string? Validate() =>
        Point != null && Entity != null ? "Give a point or an entity, not both."
        : Point is { } p && !EnvironmentMath.IsFinite(p) ? "The point must be three numbers."
        : null;
}

/// <summary>One gravity source that reaches the place.</summary>
public sealed record GravitySource
{
    /// <summary>The planet's or gravity generator block's entity id.</summary>
    public string Id { get; init; } = "";
    /// <summary>The planet's name. Null for generators.</summary>
    public string? Planet { get; init; }
    /// <summary>m/s2, world axes.</summary>
    public Vec3 Gravity { get; init; } = Vec3.Zero;
}

public sealed record EnvGravityResult
{
    public Vec3 Point { get; init; } = Vec3.Zero;
    /// <summary>The entity asked for. Null for a point.</summary>
    public string? EntityId { get; init; }
    /// <summary>
    /// m/s2, world axes, points down: the sum of <see cref="Sources"/>. Counts what the entity reacts to; for a point,
    /// what the local player's character reacts to.
    /// </summary>
    public Vec3 Gravity { get; init; } = Vec3.Zero;
    /// <summary>Length of <see cref="Gravity"/> in m/s2.</summary>
    public double Strength { get; init; }
    /// <summary>The same in g (9.80665 m/s2).</summary>
    public double G { get; init; }
    /// <summary>What the game applies to the entity (for a block: to its grid) this tick. Null for a point, or when it never feels gravity.</summary>
    public Vec3? Applied { get; init; }
    public List<GravitySource> Sources { get; init; } = [];
}

/// <summary>
/// The nearest planet's generated terrain below or above a place. Digging and other terrain changes are not in it, nor is
/// water: env.raycast finds what is really there, near players and grids.
/// </summary>
public sealed record EnvSurfaceResult
{
    public Vec3 Point { get; init; } = Vec3.Zero;
    public string? EntityId { get; init; }
    public string PlanetId { get; init; } = "";
    public string PlanetName { get; init; } = "";
    /// <summary>Unit vector from the planet's center to the place.</summary>
    public Vec3 Up { get; init; } = Vec3.Zero;
    /// <summary>Above the planet's zero level (what its altimeter calls 0 m). Always there, needs no terrain data.</summary>
    public double ZeroLevelAltitude { get; init; }
    /// <summary>False when the game didn't load the terrain data in time: then the fields below are null and <see cref="Note"/> says so.</summary>
    public bool Loaded { get; init; }
    /// <summary>Metres above the terrain straight below; negative below it.</summary>
    public double? Altitude { get; init; }
    public Vec3? Surface { get; init; }
    /// <summary>Voxel material on the surface.</summary>
    public string? Material { get; init; }
    public string? Biome { get; init; }
    public string? Note { get; init; }
}

// ---- env.planets ----

public sealed record PlanetInfo
{
    /// <summary>Entity id, for selectors.</summary>
    public string Id { get; init; } = "";
    /// <summary>Stays the same between world loads.</summary>
    public string PlanetId { get; init; } = "";
    public string Name { get; init; } = "";
    public Vec3 Center { get; init; } = Vec3.Zero;
    public double Radius { get; init; }
    /// <summary>No terrain is lower than this (metres from the center).</summary>
    public double LowestHillRadius { get; init; }
    /// <summary>No terrain is higher than this.</summary>
    public double HighestHillRadius { get; init; }
    /// <summary>Where the planet's altimeter shows 0 m.</summary>
    public double ZeroLevelRadius { get; init; }
}

public sealed record EnvPlanetsResult
{
    public List<PlanetInfo> Planets { get; init; } = [];
}

// ---- env.raycast ----

/// <summary>
/// A ray against the physics world. It ends at ToPoint or ToEntity, or runs along Direction. An entity as start or end means
/// the center of its bounds. The start entity never blocks its own ray, nor does its grid (for a block or a seated character).
/// </summary>
public sealed record EnvRaycastParams
{
    public const double MaxLength = 10_000;
    public const double DefaultLength = 1_000;
    public const int MaxIgnored = 16;

    /// <summary>Start, world metres. Leave out both starts for the local player.</summary>
    public Vec3? FromPoint { get; init; }
    public string? FromEntity { get; init; }
    public Vec3? ToPoint { get; init; }
    public string? ToEntity { get; init; }
    /// <summary>World axes, any length above 0.</summary>
    public Vec3? Direction { get; init; }
    /// <summary>Metres. With a target: how far to go towards (and past) it, instead of stopping there. Default with a direction: 1000.</summary>
    public double? Length { get; init; }
    /// <summary>Selectors of entities the ray goes through. A block stands for its whole grid. Terrain can't be ignored.</summary>
    public List<string>? Ignore { get; init; }

    public string? Validate()
    {
        if (FromPoint != null && FromEntity != null)
            return "Start at a point or at an entity, not both.";
        if ((ToPoint != null ? 1 : 0) + (ToEntity != null ? 1 : 0) + (Direction != null ? 1 : 0) != 1)
            return "Give one target: a point, an entity or a direction.";
        foreach (Vec3? v in new[] { FromPoint, ToPoint, Direction })
            if (v is { } given && !EnvironmentMath.IsFinite(given))
                return "Points and directions must be three numbers.";
        if (Direction is { } d && EnvironmentMath.Normalize(d) == null)
            return "The direction must not be 0,0,0.";
        if (Length is { } l && !(l > 0 && l <= MaxLength))
            return $"length goes from above 0 to {MaxLength} m.";
        return Ignore is { Count: > MaxIgnored } ? $"At most {MaxIgnored} entities can be ignored." : null;
    }
}

public sealed record RayHitBlock
{
    public string Id { get; init; } = "";
    /// <summary>Display name of the block type.</summary>
    public string TypeName { get; init; } = "";
    /// <summary>Stable name of the block type.</summary>
    public string TypeId { get; init; } = "";
    /// <summary>The block's first occupied cell, as in blocks.list.</summary>
    public int[] Cell { get; init; } = [];
}

public sealed record EnvRaycastResult
{
    public bool Hit { get; init; }
    public Vec3 From { get; init; } = Vec3.Zero;
    /// <summary>Where the ray ends when nothing is in the way.</summary>
    public Vec3 To { get; init; } = Vec3.Zero;
    public Vec3? Position { get; init; }
    /// <summary>The surface's normal at the hit, as the physics engine gives it.</summary>
    public Vec3? Normal { get; init; }
    /// <summary>Metres from the start.</summary>
    public double? Distance { get; init; }
    public string? EntityId { get; init; }
    /// <summary>The type label of entities.query: CubeGrid, Character, Planet, Voxel...</summary>
    public string? Kind { get; init; }
    /// <summary>Grid, player or planet name.</summary>
    public string? Name { get; init; }
    /// <summary>The block that was hit, on grids.</summary>
    public RayHitBlock? Block { get; init; }
    /// <summary>The voxel material that was hit, on terrain.</summary>
    public string? Material { get; init; }
    /// <summary>Why a miss may be wrong.</summary>
    public string? Note { get; init; }
}

// ---- env.air ----

public sealed record EnvAirParams
{
    /// <summary>A character, grid, block or floating object (selector). Leave out for the local player's character.</summary>
    public string? Entity { get; init; }
}

public sealed record EnvAirResult
{
    /// <summary>The entity the game measures at: for a block, its grid.</summary>
    public string EntityId { get; init; } = "";
    public string? Name { get; init; }
    public Vec3 Point { get; init; } = Vec3.Zero;
    /// <summary>0 without atmosphere.</summary>
    public double Density { get; init; }
    /// <summary>What the air is made of. Null without atmosphere.</summary>
    public string? Resource { get; init; }
}

// ---- maths ----

public static class EnvironmentMath
{
    /// <summary>m/s2 per g, the game's own value.</summary>
    public const double StandardGravity = 9.80665;

    public static bool IsFinite(Vec3 v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    public static double Length(Vec3 v) => v.DistanceTo(Vec3.Zero);

    public static Vec3 Add(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    public static Vec3 Subtract(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    public static Vec3 Scale(Vec3 v, double by) => new(v.X * by, v.Y * by, v.Z * by);

    /// <summary>Null when the vector has no direction.</summary>
    public static Vec3? Normalize(Vec3 v)
    {
        // Scaled first, so tiny and huge vectors neither vanish nor overflow when squared.
        double largest = Math.Max(Math.Abs(v.X), Math.Max(Math.Abs(v.Y), Math.Abs(v.Z)));
        if (!(largest > 0) || !double.IsFinite(largest))
            return null;
        var scaled = new Vec3(v.X / largest, v.Y / largest, v.Z / largest);
        return Scale(scaled, 1 / Length(scaled));
    }

    /// <summary>A ray's end: at the target, or length metres towards it. Null when start and target are the same.</summary>
    public static Vec3? RayEnd(Vec3 from, Vec3 target, double? length) =>
        Normalize(Subtract(target, from)) is not { } direction ? null
        : length is { } l ? Add(from, Scale(direction, l)) : target;

    /// <summary>The shortest distance from a point to the line between two others.</summary>
    public static double DistanceToSegment(Vec3 point, Vec3 from, Vec3 to)
    {
        Vec3 line = Subtract(to, from), offset = Subtract(point, from);
        double squared = line.X * line.X + line.Y * line.Y + line.Z * line.Z;
        double along = squared > 0 ? (offset.X * line.X + offset.Y * line.Y + offset.Z * line.Z) / squared : 0;
        return point.DistanceTo(Add(from, Scale(line, Math.Clamp(along, 0, 1))));
    }

    /// <summary>
    /// Whether a gravity source reaches a point, given relative to it and along its axes. Its area is a sphere, or a box for
    /// the other shapes, with range as radius or half its side.
    /// </summary>
    public static bool InGravityRange(Vec3 local, double range, bool sphere) => sphere
        ? Length(local) <= range
        : Math.Abs(local.X) <= range && Math.Abs(local.Y) <= range && Math.Abs(local.Z) <= range;

    /// <summary>The planet whose radius is nearest to a point. Null without planets.</summary>
    public static PlanetInfo? Nearest(IEnumerable<PlanetInfo> planets, Vec3 point) =>
        planets.MinBy(p => p.Center.DistanceTo(point) - p.Radius);
}
