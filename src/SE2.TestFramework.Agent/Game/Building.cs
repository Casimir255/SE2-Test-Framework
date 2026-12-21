using Keen.Game2.Simulation.GameSystems.BlockPlacement;
using Keen.Game2.Simulation.GameSystems.Movement;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.Multiplayer.Data;
using Keen.VRage.DCS.Builders;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics.Data;
using SE2Core;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Agent.Game;

/// <summary>
/// Placing, removing, damaging and repairing blocks, and a grid's motion. Server tick.
/// Verified against 4.1.1.97 by decompile:
///   DefaultPrefabsPostProcessor.DefaultPrefabs maps an EntityCompositeDefinition to the prefab the block menu and undo spawn
///   Placing follows AddRemoveBlocksBase.SpawnBlocks (undo): the builder's ChildTransform is relative to the grid, the grid is
///   the bundle root's parent. Undo records and progression are left out. BlockPlacementTester is the placer's own check.
///   A new or removed block reaches the grid's block storage on a later grid job, and splitting follows from that
///   DealDamage takes health points and sets IsDestroyed at once; the entity closes later
///   ChangeBuildProgress raises the health first, then the build progress, and takes no items
/// </summary>
internal static partial class Building
{
    private const float CellSize = 0.25f;

    // ---------------- block types ----------------

    private sealed record Entry(PrefabDefinition Prefab, CubeBlockDefinition Block, ItemType Names);

    private static List<Entry> Catalogue()
    {
        var all = new List<Entry>();
        var seen = new HashSet<Guid>();
        // Most blocks come twice, as the server's and the client's entity. Only the first can be built on the server.
        var server = new HashSet<Guid>();
        var client = new HashSet<Guid>();
        foreach (PrefabBindingDefinition pair in Singleton<DefinitionManager>.Instance.GetDefinitionsOfTypeAndDescendants<PrefabBindingDefinition>())
        {
            server.Add(pair.ServerComposite);
            client.Add(pair.ClientPrefab);
        }
        foreach (var (composite, prefab) in Singleton<DefinitionManager>.Instance.GetPostProcessor<DefaultPrefabsPostProcessor>().DefaultPrefabs)
        {
            if (client.Contains(prefab.Guid) && !server.Contains(composite.Guid))
                continue;
            if (composite.TryGetDefinition<CubeBlockComponent, CubeBlockDefinition>() is not { } block || !seen.Add(block.Guid))
                continue;
            all.Add(new Entry(prefab, block, new ItemType
            {
                Id = block.Guid.ToString(),
                Name = block.DebugNameShort,
                DisplayName = block.LocalizableBlockTypeDisplayName.ToString().Plain(),
            }));
        }
        return all;
    }

    public static BlockTypesResult Types(BlockTypesParams p)
    {
        var matches = Catalogue().Where(e => ItemNames.Matches(e.Names, p.NameContains))
            .OrderBy(e => e.Names.Name, StringComparer.OrdinalIgnoreCase).ToList();
        return new BlockTypesResult
        {
            Types = matches.Take(p.Limit).Select(e =>
            {
                Vector3I size = e.Block.BoundingBox.GetSizeIncludingMax();
                return new BlockType
                {
                    Id = e.Names.Id,
                    Name = e.Names.Name,
                    DisplayName = e.Names.DisplayName,
                    Size = [size.X, size.Y, size.Z],
                    MaxHealth = e.Block.MaxHealth,
                };
            }).ToList(),
            TotalMatched = matches.Count,
            Truncated = matches.Count > p.Limit,
        };
    }

    private static Entry Type(string wanted)
    {
        var all = Catalogue();
        try
        {
            ItemType found = ItemNames.Resolve(all.Select(e => e.Names).ToList(), wanted, "block type", Methods.BlocksTypes);
            return all.First(e => e.Names.Id == found.Id);
        }
        catch (FormatException ex) { throw new RpcException(ErrorCodes.InvalidParams, ex.Message); }
    }

    // ---------------- blocks.place ----------------

    public sealed record Placed(Entity Block, GridBefore Before);

    public static Placed Place(Session server, BlockPlaceParams p)
    {
        CubeGridComponent grid = Blocks.Grid(server, p.Grid);
        Entry type = Type(p.Type);
        if (type.Block.OccupiedGridCellsGroups.IsDefaultOrEmpty)
            throw new RpcException(ErrorCodes.InvalidParams, $"{type.Names.Name} takes up no cells, so it can't be placed.");

        var (forward, up) = GridAxes.Orientation(p.Forward, p.Up);
        Quaternion rotation = Quaternion.CreateFromForwardUp(Direction(forward), Direction(up));
        // The game positions a block by its own origin; the caller means the cell that blocks.get reports.
        var cell = new Vector3I(p.Cell![0], p.Cell[1], p.Cell[2]);
        Vector3I origin = cell - type.Block.GetTransformedOccupiedCellGroups(new RelativeTransform(Vector3.Zero, rotation))[0].Min;
        var transform = new RelativeTransform(new Vector3(origin.X, origin.Y, origin.Z) * CellSize, rotation);

        // Even without the game's checks: two blocks in one cell would corrupt the grid's block storage.
        foreach (BoundingBoxI area in type.Block.GetTransformedOccupiedCellGroups(transform))
            if (!grid.IsAreaEmpty(area) || !grid.IsAreaFreeOfBlocksBeingAdded(area))
                throw new RpcException(ErrorCodes.InvalidParams, $"{type.Names.Name} doesn't fit there: {Occupant(grid, area)}. Nothing was placed.");

        EntityObjectBuilder builder = type.Prefab.Get();
        builder.OB<ChildTransformComponent, ChildTransformComponentObjectBuilder>().Transform = transform;
        IdentityId owner = World.Find<OwnershipComponent>(grid.Entity)?.Owner ?? default;
        if (!p.SkipChecks)
        {
            var config = Singleton<DefinitionManager>.Instance.GetConfiguration<BlockPlacerConfiguration>();
            BuildResultEnum result = new BlockPlacementTester(server, config, owner)
                .IsPlacementPossible(new GridPlacementTarget(grid), new List<EntityObjectBuilder> { builder });
            if (result != BuildResultEnum.Success)
                throw new RpcException(ErrorCodes.InvalidParams, $"The game refuses {type.Names.Name} there: {Explain(result)}. Nothing was placed.");
        }

        GridBefore before = Remember(server, grid);
        var bundle = new EntityBundle();
        Entity stub = EntityAllocator.AllocateStub();
        bundle.Add(builder, stub, isRoot: true);
        OwnershipSessionComponent.ChangeOwnership(bundle, owner);
        Entity[] spawned = server.Get<IEntitySpawner>().SpawnBundle(new GameEntitySerializer.BundleInitArgs
        {
            Bundle = bundle,
            EntityParents = new Dictionary<Entity, Entity> { [stub] = grid.Entity },
        });
        Entity block = spawned.FirstOrDefault(e => World.Find<CubeBlockComponent>(e) != null)
            ?? throw new RpcException(ErrorCodes.InternalError, $"The game spawned {spawned.Length} entities for {type.Names.Name}, but no block.");
        Effects(server, s => s.OnBlocksAdded([block], new BoundingBox(Vector3.Zero, Vector3.Zero)));
        Log.Write($"blocks.place: {type.Names.Name} at {string.Join(',', p.Cell)} on {before.Id}, block {block.DEntity}");
        return new Placed(block, before);
    }

    public static BlockPlaceResult PlacedBlock(Session server, Placed placed)
    {
        if (!World.InScene(server, placed.Block) || World.Find<CubeBlockComponent>(placed.Block) is not { } block)
        {
            var pieces = NewPieces(server, placed.Before);
            throw new RpcException(ErrorCodes.NotFound, "The block was placed, but the game took it off the grid again"
                + (pieces.Count > 0 ? $", as grid {string.Join(", ", pieces.Select(g => g.Id))}: it wasn't attached to anything." : "."));
        }
        var facing = new IntegerOrientation(block.Entity.Data.Get<RelativeTransform>().Orientation);
        return new BlockPlaceResult
        {
            Block = Blocks.Details(block),
            Forward = facing.Forward.ToString().ToLowerInvariant(),
            Up = facing.Up.ToString().ToLowerInvariant(),
        };
    }

    private static Vector3 Direction(string name) => name switch
    {
        GridAxes.Forward => new Vector3(0, 0, -1),
        GridAxes.Backward => new Vector3(0, 0, 1),
        GridAxes.Left => new Vector3(-1, 0, 0),
        GridAxes.Right => new Vector3(1, 0, 0),
        GridAxes.Up => new Vector3(0, 1, 0),
        _ => new Vector3(0, -1, 0),
    };

    private static string Occupant(CubeGridComponent grid, BoundingBoxI area)
    {
        for (int x = area.Min.X; x <= area.Max.X; x++)
            for (int y = area.Min.Y; y <= area.Max.Y; y++)
                for (int z = area.Min.Z; z <= area.Max.Z; z++)
                    if (grid.CubeBlockStorage.TryGetCubeBlock(new Vector3I(x, y, z)) is { } b)
                        return $"cell {x},{y},{z} is occupied by {Blocks.TypeNameOf(b)} {b.Entity.DEntity}";
        return "another block is just being added there";
    }

    private static string Explain(BuildResultEnum result)
    {
        var reasons = new List<string>();
        void Add(BuildResultEnum flag, string reason)
        {
            if ((result & flag) != 0)
                reasons.Add(reason);
        }
        Add(BuildResultEnum.FailedOccupiedGridCells, "the cells are occupied");
        Add(BuildResultEnum.FailedOccupiedCollision, "something is in the way");
        Add(BuildResultEnum.FailedOccupiedVoxel, "terrain is in the way");
        Add(BuildResultEnum.FailedMissingMountPoint, "it is not attached to any block (its mount points and a neighbour's must meet; try another cell or orientation)");
        Add(BuildResultEnum.FailedDistance, "it is too far away");
        Add(BuildResultEnum.FailedOwnership, "the grid's owner doesn't allow it");
        Add(BuildResultEnum.FailedPCU, "the owner's block limit (PCU) is reached");
        Add(BuildResultEnum.FailedGameplayRules, "the world's rules don't allow it");
        Add(BuildResultEnum.FailedUnsupported, "it is not supported there");
        return reasons.Count > 0 ? string.Join("; ", reasons) : result.ToString();
    }

    /// <summary>Sound and particles only, so a failure is no reason to fail the call.</summary>
    private static void Effects(Session server, Action<IBlockPlacement> show)
    {
        try { show(server.Get<IBlockPlacement>()); }
        catch (Exception ex) { Log.Write($"block effects failed: {ex.Message}"); }
    }

    // ---------------- blocks.remove, blocks.damage, blocks.repair ----------------

    /// <summary>What is needed to tell afterwards what became of a grid.</summary>
    public sealed record GridBefore(Entity Grid, string Id, string? Name, HashSet<string> AllGrids);

    private static GridBefore Remember(Session server, CubeGridComponent grid)
    {
        var all = new HashSet<string>();
        foreach (Entity e in server.Entities)
            if (World.IsGrid(e))
                all.Add(e.DEntity.ToString());
        return new GridBefore(grid.Entity, grid.Entity.DEntity.ToString(), World.NameOf(grid.Entity), all);
    }

    private static CubeGridComponent GridOf(CubeBlockComponent block) => block.Grid
        ?? throw new RpcException(ErrorCodes.NotFound, $"{Blocks.TypeNameOf(block)} is not on a grid (it is just being added or removed).");

    public static (BlockRemoveResult Result, GridBefore Before) Remove(Session server, BlockRef r)
    {
        CubeBlockComponent block = Blocks.Resolve(server, r);
        CubeGridComponent grid = GridOf(block);
        GridBefore before = Remember(server, grid);
        var result = new BlockRemoveResult
        {
            BlockId = block.Entity.DEntity.ToString(),
            TypeName = Blocks.TypeNameOf(block),
            TypeId = block.Definition.DebugNameShort,
        };
        Effects(server, s => s.OnBlocksRemoved([block.Entity]));
        grid.RemoveBlock(block);
        Log.Write($"blocks.remove: {result.TypeId} {result.BlockId} on {before.Id}");
        return (result, before);
    }

    public static (BlockDamageResult Result, GridBefore Before) Damage(Session server, BlockDamageParams p)
    {
        CubeBlockComponent block = Blocks.Resolve(server, p);
        GridBefore before = Remember(server, GridOf(block));
        double max = block.Definition.MaxHealth;
        double health = block.HealthIntegrity;
        block.DealDamage(new BlockDamageInfo((float)(p.Amount ?? p.Fraction!.Value * max)));
        return (new BlockDamageResult
        {
            BlockId = block.Entity.DEntity.ToString(),
            TypeName = Blocks.TypeNameOf(block),
            TypeId = block.Definition.DebugNameShort,
            MaxHealth = max,
            HealthBefore = health,
            HealthAfter = block.HealthIntegrity,
            Destroyed = block.IsDestroyed,
        }, before);
    }

    public static GridAftermath Aftermath(Session server, GridBefore before)
    {
        CubeGridComponent? grid = World.InScene(server, before.Grid) ? World.Find<CubeGridComponent>(before.Grid) : null;
        return new GridAftermath
        {
            GridId = before.Id,
            GridName = before.Name,
            BlocksLeft = grid?.CubeBlockStorage.CubeBlockCount ?? 0,
            Gone = grid == null,
            SplitOff = NewPieces(server, before),
        };
    }

    private static List<GridPiece> NewPieces(Session server, GridBefore before)
    {
        var pieces = new List<GridPiece>();
        foreach (Entity e in server.Entities)
            if (World.Find<CubeGridComponent>(e) is { SpawnedFromSplit: true } grid && !before.AllGrids.Contains(e.DEntity.ToString()))
                pieces.Add(new GridPiece { Id = e.DEntity.ToString(), Name = World.NameOf(e), Blocks = grid.CubeBlockStorage.CubeBlockCount });
        return pieces;
    }

    public static BlockRepairResult Repair(Session server, BlockRepairParams p)
    {
        CubeBlockComponent block = Blocks.Resolve(server, p);
        double health = block.HealthIntegrity, built = block.BuildProgress;
        CubeBlockComponent.IntegrityChangeResults result = block.ChangeBuildProgress((float)(p.Ratio ?? 1));
        return new BlockRepairResult
        {
            BlockId = block.Entity.DEntity.ToString(),
            TypeName = Blocks.TypeNameOf(block),
            TypeId = block.Definition.DebugNameShort,
            MaxHealth = block.Definition.MaxHealth,
            HealthBefore = health,
            HealthAfter = block.HealthIntegrity,
            BuildProgressBefore = built,
            BuildProgressAfter = block.BuildProgress,
            Note = (result & CubeBlockComponent.IntegrityChangeResults.FailureAreaOccupied) != 0 ? "Something is where a broken part of the block has to go, so not everything was repaired."
                : (result & CubeBlockComponent.IntegrityChangeResults.IntegrityChangeBlocked) != 0 ? "The game blocked some of the repair." : null,
        };
    }

    // ---------------- grids.velocity, grids.static ----------------

    private static GridPhysicsComponent Physics(CubeGridComponent grid) => World.Find<GridPhysicsComponent>(grid.Entity)
        ?? throw new RpcException(ErrorCodes.InvalidParams, "This grid has no physics.");

    public static GridVelocityResult Velocity(Session server, GridVelocityParams p)
    {
        CubeGridComponent grid = Blocks.Grid(server, p.Grid);
        Entity e = grid.Entity;
        bool isStatic = Physics(grid).GridMotionType == BodyArgs.Motion.Static;
        bool set = p.Linear != null || p.Angular != null;
        if (set)
        {
            if (isStatic)
                throw new RpcException(ErrorCodes.InvalidParams, $"{p.Grid} is a static grid (a station), so it can't move. {Methods.GridsStatic} makes it dynamic.");
            var limits = server.Get<IVelocityLimitProvider>();
            CheckLimit("linear", p.Linear, limits.LinearVelocityLimit, "m/s");
            CheckLimit("angular", p.Angular, limits.AngularVelocityLimit, "rad/s");
            if (!e.Data.Has<RigidBodyData>())
                throw new RpcException(ErrorCodes.InvalidParams, $"{p.Grid} has no rigid body of its own right now.");
            var data = e.Data;
            ref RigidBodyData body = ref data.GetWritePtr<RigidBodyData>();
            if (p.Linear is { } l)
                body.LinearVelocity = new Vector3((float)l.X, (float)l.Y, (float)l.Z);
            if (p.Angular is { } a)
                body.AngularVelocity = new Vector3((float)a.X, (float)a.Y, (float)a.Z);
        }
        e.Data.TryGet<RigidBodyData>(out var now);
        return new GridVelocityResult
        {
            GridId = e.DEntity.ToString(),
            GridName = World.NameOf(e),
            Static = isStatic,
            Linear = ToVec3(now.LinearVelocity),
            Angular = ToVec3(now.AngularVelocity),
            Note = set && grid.GetAllGridsInShip().Any(g => g != e)
                ? "Other grids are attached. Only this one was given the velocity, so they will drag on it." : null,
        };
    }

    private static void CheckLimit(string what, Vec3? wanted, double limit, string unit)
    {
        // A little slack: the limit is a float.
        if (wanted is { } v && v.DistanceTo(Vec3.Zero) > limit + 1e-6)
            throw new RpcException(ErrorCodes.InvalidParams, FormattableString.Invariant(
                $"{what} is {v.DistanceTo(Vec3.Zero):0.###} {unit} in total; this world allows {limit:0.###}. Nothing was changed."));
    }

    private static Vec3 ToVec3(Vector3 v) => new(v.X, v.Y, v.Z);

    public static GridStaticResult Static(Session server, GridStaticParams p)
    {
        CubeGridComponent grid = Blocks.Grid(server, p.Grid);
        GridPhysicsComponent physics = Physics(grid);
        bool was = physics.GridMotionType == BodyArgs.Motion.Static;
        if (p.Static is { } wanted)
            physics.SetGridMotion(wanted);
        bool now = physics.GridMotionType == BodyArgs.Motion.Static;
        return new GridStaticResult
        {
            GridId = grid.Entity.DEntity.ToString(),
            GridName = World.NameOf(grid.Entity),
            Static = now,
            Changed = now != was,
            // ConvertGridToDynamicWhenNotAnchoredComponent
            Note = now && !was
                ? "The game makes a static grid that touches no terrain dynamic again when it next checks: after loading, or when blocks or terrain near it are removed."
                : null,
        };
    }
}
