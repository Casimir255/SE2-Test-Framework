using Keen.Game2.Simulation.GameSystems.RangedAffectGenerators.Atmosphere;
using Keen.Game2.Simulation.GameSystems.RangedAffectGenerators.Gravity;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.Shared;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.Gravity;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Queries;
using Keen.VRage.Voxels.Components;
using Keen.VRage.Voxels.Definitions;
using Keen.VRage.Voxels.Storage.Planet;
using Keen.VRage.Voxels.Storage.Streamables;
using SE2.TestFramework.Protocol;
using KeenTask = Keen.VRage.Library.Threading.Task;
using static Keen.VRage.Library.Threading.TaskExtensions;

namespace SE2.TestFramework.Agent.Game;

/// <summary>
/// Gravity, rays, planets, terrain and air. Server tick unless noted; nothing here changes the world. Verified against
/// 4.1.1.97 by decompile:
///   IGravitySystem.GetGravityAtPoint only sums the generators its probe entity is already inside of, so it is wrong away from
///   the probe. GravityGeneratorComponent.GetGravityAtPoint is one generator's part, without a range check: the range is a
///   trigger, a sphere or (field, cylinder) a box of AffectDistance around it. GravityTypesBitField says who it pulls.
///   IPhysics is a session component. Terrain bodies are chunks bound to the planet's entity, there only near objects.
///   GridPhysicsComponent.TryGetBlockFromHit is how the game's own tools find the block.
///   VoxelPlanetComponent.QuerySurfacePosition reads the heightmap, whose tiles are streamed: with pinned: true it BLOCKS until
///   they are loaded (up to a minute). So pin them first with a VoxelResourceLoading, wait off the tick, then read unpinned.
///   AirData is only kept on characters, grids and floating objects; an atmosphere's density and full-density distance are
///   private, so there is no air at a point.
/// </summary>
internal static class Surroundings
{
    private static readonly TimeSpan TerrainTimeout = TimeSpan.FromSeconds(10);
    /// <summary>Voxels around the queried direction to load. The game samples up to half a voxel to the side.</summary>
    private const int TerrainMargin = 3;

    // ---------------- places ----------------

    private static Entity Resolve(Session server, string? selector) =>
        World.ResolveOrThrow(server, string.IsNullOrWhiteSpace(selector) ? EntitySelector.LocalPlayer.ToString() : selector);

    private static WorldTransform TransformOf(Entity e) => e.Data.TryGet<WorldTransform>(out var wt) ? wt
        : throw new RpcException(ErrorCodes.NotFound, $"{e.DEntity} has no position.");

    private static (Entity? Entity, Vec3 Point) Place(Session server, EnvPlaceParams p)
    {
        if (p.Point is { } point)
            return (null, point);
        Entity e = Resolve(server, p.Entity);
        return (e, World.ToVec3(TransformOf(e).Position));
    }

    /// <summary>A character's position is at its feet and a grid's can be anywhere, so rays use the middle.</summary>
    private static Vec3 CenterOf(Entity e)
    {
        WorldTransform wt = TransformOf(e);
        return World.ToVec3(e.Data.TryGet<BoundingBoxData>(out var bounds)
            ? WorldTransform.Transform((Vector3D)bounds.BoundingBox.Center, in wt) : wt.Position);
    }

    private static Vec3 ToVec3(Vector3 v) => new(v.X, v.Y, v.Z);

    // ---------------- env.gravity ----------------

    public static EnvGravityResult Gravity(Session server, EnvPlaceParams p)
    {
        var (entity, point) = Place(server, p);
        // Gravity acts on whole grids, not on their blocks.
        Entity? body = entity == null ? null : World.GridOf(server, entity) ?? entity;
        Entity? feels = body != null && body.Data.Has<CanBeAffectedByGravity>() ? body : World.ServerLocalCharacter(server);
        int? types = feels != null && feels.Data.TryGet<CanBeAffectedByGravity>(out var affected) ? affected.GravityTypeBitField : null;

        Vector3D position = World.ToVector3D(point);
        var sources = new List<GravitySource>();
        Vec3 sum = Vec3.Zero;
        foreach (Entity e in server.GetEntitiesOfType<GravityGeneratorComponent>())
        {
            if (e.Data.Has<DisabledTag>() || !e.Data.TryGet<WorldTransform>(out var wt))
                continue;
            Vec3 local = World.ToVec3(WorldTransform.TransformInv(position, wt));
            foreach (Component c in e.Components)
            {
                if (c is not GravityGeneratorComponent source
                    || (types is { } bits && (bits & source.Definition.GravityTypesBitField) == 0)
                    || !EnvironmentMath.InGravityRange(local, source.AffectDistance, source.GravityShape == GravityShapeType.Spherical))
                    continue;
                Vec3 pull = ToVec3(source.GetGravityAtPoint(position).GravitySum);
                sum = EnvironmentMath.Add(sum, pull);
                sources.Add(new GravitySource
                {
                    Id = e.DEntity.ToString(),
                    Planet = World.Find<VoxelPlanetComponent>(e)?.Name,
                    Gravity = pull,
                });
            }
        }

        double strength = EnvironmentMath.Length(sum);
        return new EnvGravityResult
        {
            Point = point,
            EntityId = entity?.DEntity.ToString(),
            Gravity = sum,
            Strength = strength,
            G = strength / EnvironmentMath.StandardGravity,
            // The game removes GravityEffectData outside of all gravity.
            Applied = body == null || !body.Data.Has<CanBeAffectedByGravity>() ? null
                : body.Data.TryGet<GravityEffectData>(out var applied) ? ToVec3(applied.GravitySum) : Vec3.Zero,
            Sources = sources,
        };
    }

    // ---------------- env.planets ----------------

    public static EnvPlanetsResult Planets(Session server) => new() { Planets = PlanetsOf(server).Select(p => p.Info).ToList() };

    private static List<(VoxelPlanetComponent Planet, PlanetInfo Info)> PlanetsOf(Session server)
    {
        var planets = new List<(VoxelPlanetComponent, PlanetInfo)>();
        foreach (Entity e in server.GetEntitiesOfType<VoxelPlanetComponent>())
            if (World.Find<VoxelPlanetComponent>(e) is { } planet)
                planets.Add((planet, new PlanetInfo
                {
                    Id = e.DEntity.ToString(),
                    PlanetId = planet.Id.ToString(),
                    Name = planet.Name,
                    Center = World.ToVec3(TransformOf(e).Position),
                    Radius = planet.Radius,
                    LowestHillRadius = planet.AtmosphereRadius, // despite its name: radius and lowest hill
                    HighestHillRadius = planet.RadiusWithMaxHills,
                    ZeroLevelRadius = planet.ZeroGroundRadius,
                }));
        return planets;
    }

    // ---------------- env.raycast ----------------

    public static EnvRaycastResult Raycast(Session server, EnvRaycastParams p)
    {
        var ignored = new HashSet<DEntity>();
        Vec3 from;
        if (p.FromPoint is { } start)
            from = start;
        else
        {
            Entity e = Resolve(server, p.FromEntity);
            from = CenterOf(e);
            Ignore(server, e, ignored);
            if (World.Find<SeatableComponent>(e)?.CurrentSeat is { } seat)
                Ignore(server, seat.Entity, ignored);
        }
        foreach (string selector in p.Ignore ?? [])
        {
            Entity e = World.ResolveOrThrow(server, selector);
            if (World.Find<VoxelStorageComponentBase>(e) != null)
                throw new RpcException(ErrorCodes.InvalidParams, $"{selector} is terrain, which can't be ignored.");
            Ignore(server, e, ignored);
        }

        double? length = p.Length ?? (p.Direction != null ? EnvRaycastParams.DefaultLength : null);
        Vec3 target = p.ToPoint ?? (p.ToEntity != null ? CenterOf(World.ResolveOrThrow(server, p.ToEntity)) : Vec3.Zero);
        Vec3 to = (p.Direction is { } direction ? EnvironmentMath.Add(from, EnvironmentMath.Scale(EnvironmentMath.Normalize(direction)!, length!.Value))
                : EnvironmentMath.RayEnd(from, target, length))
            ?? throw new RpcException(ErrorCodes.InvalidParams, "The ray starts at its target.");
        if (p.Length == null && from.DistanceTo(to) is var distance and > EnvRaycastParams.MaxLength)
            throw new RpcException(ErrorCodes.InvalidParams, FormattableString.Invariant(
                $"The target is {distance:0} m away, rays reach {EnvRaycastParams.MaxLength} m. Give a length to only go part of the way."));

        if (Cast(server, from, to, ignored) is not { } hit)
            return new EnvRaycastResult { From = from, To = to, Note = MissNote(server, from, to) };

        Vec3 position = World.ToVec3(hit.Position);
        var result = new EnvRaycastResult
        {
            Hit = true,
            From = from,
            To = to,
            Position = position,
            Normal = ToVec3(hit.Normal),
            Distance = from.DistanceTo(position),
            EntityId = hit.Body.ToString(),
        };
        return Entity.TryGetFromDataEntity(new DEntityContext(server.Scene, hit.Body)) is { } body ? Identify(result, body, hit) : result;
    }

    private static void Ignore(Session server, Entity e, HashSet<DEntity> ignored)
    {
        ignored.Add(e.DEntity);
        if (World.GridOf(server, e) is { } grid)
            ignored.Add(grid.DEntity);
    }

    private static SweepQueryHit? Cast(Session server, Vec3 from, Vec3 to, HashSet<DEntity> ignored)
    {
        using Buffer<DEntity> ignoredBuffer = default;
        foreach (DEntity e in ignored)
            ignoredBuffer.Add(e);
        RayCastArgs args = RayCastArgs.CreateFromTo(World.ToVector3D(from), World.ToVector3D(to));
        args.IgnoredEntities = ignoredBuffer;
        using Buffer<SweepQueryHit> hits = default;
        server.SessionComponents.Single<IPhysics>().CastRay(hits, in args, CollisionPreset.Closest);
        return hits.Count > 0 ? hits[0] : null;
    }

    private static EnvRaycastResult Identify(EnvRaycastResult result, Entity body, SweepQueryHit hit)
    {
        RayHitBlock? block = null;
        if (World.Find<GridPhysicsComponent>(body)?.TryGetBlockFromHit(hit.SubCollider, hit.Position, hit.Normal) is { } blockEntity
            && World.Find<CubeBlockComponent>(blockEntity) is { } b)
        {
            Vector3I cell = b.GetFirstOccupiedCell();
            block = new RayHitBlock
            {
                Id = blockEntity.DEntity.ToString(),
                TypeName = Blocks.TypeNameOf(b),
                TypeId = b.Definition.DebugNameShort,
                Cell = [cell.X, cell.Y, cell.Z],
            };
        }
        // The material index only means something on terrain.
        string? material = World.Find<VoxelStorageComponentBase>(body) != null
            && Singleton<DefinitionManager>.Instance.GetPostProcessor<VoxelMaterialDefinitionPostProcessor>().TryGetMaterialFromQueryHit(in hit, out var voxel)
            ? voxel.DebugNameShort : null;
        return result with
        {
            EntityId = body.DEntity.ToString(),
            Kind = AgentMethods.Classify(AgentMethods.ComponentNames(body)),
            Name = World.Find<VoxelPlanetComponent>(body)?.Name ?? World.NameOf(body),
            Block = block,
            Material = material,
        };
    }

    private static string? MissNote(Session server, Vec3 from, Vec3 to)
    {
        foreach (var (_, planet) in PlanetsOf(server))
            if (EnvironmentMath.DistanceToSegment(planet.Center, from, to) <= planet.HighestHillRadius)
                return $"The ray passes {planet.Name} at terrain height. Terrain can only be hit near players and grids, where the game has loaded it. {Methods.EnvSurface} works everywhere.";
        return null;
    }

    // ---------------- env.surface ----------------

    private sealed record Terrain(VoxelPlanetComponent Planet, PlanetInfo Info, string? EntityId, Vec3 Point, Vec3 Up)
    {
        public Vec3 At(double radius) => EnvironmentMath.Add(Info.Center, EnvironmentMath.Scale(Up, radius));
    }

    /// <summary>Any thread.</summary>
    public static async Task<EnvSurfaceResult> SurfaceAsync(EnvPlaceParams p)
    {
        var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var (terrain, pins) = await Dispatch.OnServerTick(() =>
        {
            Session server = AgentMethods.Server();
            Terrain t = FindTerrain(server, p);
            return (t, Load(server, t, loaded));
        });
        try
        {
            if (await Task.WhenAny(loaded.Task, Task.Delay(TerrainTimeout)) != loaded.Task)
                return Describe(terrain) with { Note = $"The game did not load the terrain data within {TerrainTimeout.TotalSeconds:0} s. Try again." };
            await loaded.Task;
            return await Dispatch.OnServerTick(() => ReadTerrain(AgentMethods.Server(), terrain));
        }
        finally
        {
            // Not while the game still loads: it expects the pins to be there.
            _ = loaded.Task.ContinueWith(t =>
            {
                _ = t.Exception; // seen
                pins?.Dispose();
            }, TaskScheduler.Default);
        }
    }

    private static Terrain FindTerrain(Session server, EnvPlaceParams p)
    {
        var (entity, point) = Place(server, p);
        var planets = PlanetsOf(server);
        PlanetInfo nearest = EnvironmentMath.Nearest(planets.Select(x => x.Info), point)
            ?? throw new RpcException(ErrorCodes.NotFound, "This world has no planets.");
        Vec3 up = EnvironmentMath.Normalize(EnvironmentMath.Subtract(point, nearest.Center))
            ?? throw new RpcException(ErrorCodes.InvalidParams, $"That is the center of {nearest.Name}: every direction is up.");
        return new Terrain(planets.First(x => x.Info == nearest).Planet, nearest, entity?.DEntity.ToString(), point, up);
    }

    /// <summary>Starts loading the heightmap and material tiles around the point. The result keeps them loaded.</summary>
    private static IDisposable? Load(Session server, Terrain t, TaskCompletionSource<bool> loaded)
    {
        if (t.Planet.Storage is not IStreamableVoxelResource resource)
        {
            loaded.TrySetResult(true);
            return null;
        }
        Vector3I middle = t.Planet.WorldToStoragePosition(World.ToVector3D(t.At(t.Info.Radius)));
        var margin = new Vector3I(TerrainMargin, TerrainMargin, TerrainMargin);
        VoxelResourceLoading loading = VoxelResourceLoading.Borrow();
        // Without the read-only hint it loads every level of detail, for writing.
        IDisposable pins = resource.PerformPinRequest(0, new BoundingBoxI(middle - margin, middle + margin), loading,
            StreamableRequestFlags.ContentAndMaterial | StreamableRequestFlags.ReadOnlyHint);
        WaitKeen(loading, server.Lifetime, loaded).SkipWait();
        return pins;
    }

    private static async KeenTask WaitKeen(VoxelResourceLoading loading, object lifetime, TaskCompletionSource<bool> loaded)
    {
        try
        {
            await KeenTask.SetLifetime(lifetime);
            await loading.Wait();
            loaded.TrySetResult(true);
        }
        catch (Exception ex)
        {
            loaded.TrySetException(new RpcException(ErrorCodes.InternalError, $"Loading the terrain data failed: {ex.Message}"));
        }
        finally
        {
            loading.Dispose();
        }
    }

    private static EnvSurfaceResult Describe(Terrain t) => new()
    {
        Point = t.Point,
        EntityId = t.EntityId,
        PlanetId = t.Info.Id,
        PlanetName = t.Info.Name,
        Up = t.Up,
        ZeroLevelAltitude = t.Info.Center.DistanceTo(t.Point) - t.Info.ZeroLevelRadius,
    };

    private static EnvSurfaceResult ReadTerrain(Session server, Terrain t)
    {
        if (!World.InScene(server, t.Planet.Entity))
            throw new RpcException(ErrorCodes.NotFound, $"{t.Info.Name} disappeared.");
        // Twice: on steep ground the first sample, taken at the planet's radius, can be a bit off to the side.
        SampledPlanetPosition sample = default;
        double radius = t.Info.Radius;
        for (int i = 0; i < 2; i++)
        {
            Vector3 local = t.Planet.WorldToLocalPosition(World.ToVector3D(t.At(radius)));
            if (!t.Planet.QuerySurfacePosition(local, out sample, 0, pinned: false))
                throw new RpcException(ErrorCodes.InternalError, "The game found no surface there.");
            radius = (double)sample.SurfaceDistance * t.Planet.VoxelSize;
        }
        sample.MoveToSurface();

        var notes = new List<string>();
        string? material = Optional("material", () => t.Planet.QueryVoxelMaterial(in sample, 0, pinned: false).DebugNameShort);
        string? biome = Optional("biome", () => BiomeAt(t.Planet, sample.SamplePosition));
        return Describe(t) with
        {
            Loaded = true,
            Altitude = t.Info.Center.DistanceTo(t.Point) - radius,
            Surface = t.At(radius),
            Material = material,
            Biome = biome,
            Note = notes.Count > 0 ? string.Join(' ', notes) : null,
        };

        // Some planets may have no material or biome map; the altitude is right without them.
        string? Optional(string what, Func<string?> read)
        {
            try { return read(); }
            catch (Exception ex) when (ex is NullReferenceException or InvalidOperationException or KeyNotFoundException)
            {
                notes.Add($"The game could not read the {what}: {ex.Message}");
                return null;
            }
        }
    }

    private static string? BiomeAt(VoxelPlanetComponent planet, Vector3 local)
    {
        if (World.Find<PlanetBiomeMapComponent>(planet.Entity)?.Definition?.BiomeMap is not { } map)
            return null;
        byte key = planet.QueryBiome(local, 0, pinned: false);
        foreach (PlanetBiomeDefinition biome in map.SurfaceBiomes)
            if (biome.ColorKey == key)
                return biome.DebugNameShort;
        return null;
    }

    // ---------------- env.air ----------------

    public static EnvAirResult Air(Session server, string? selector)
    {
        Entity asked = Resolve(server, selector);
        Entity e = World.GridOf(server, asked) ?? asked;
        if (!e.Data.TryGet<AirData>(out var air))
            throw new RpcException(ErrorCodes.InvalidParams, $"The game does not measure air at {e.DEntity}, only at characters, grids and floating objects.");
        string? resource = air.Resource.String;
        return new EnvAirResult
        {
            EntityId = e.DEntity.ToString(),
            Name = World.NameOf(e),
            Point = World.ToVec3(TransformOf(e).Position),
            Density = air.Density,
            Resource = string.IsNullOrEmpty(resource) ? null : resource,
        };
    }
}
