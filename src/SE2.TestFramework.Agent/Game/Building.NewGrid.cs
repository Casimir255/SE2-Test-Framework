using Keen.Game2.Simulation.Utils;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Multiplayer.Data;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics.Data;
using SE2.TestFramework.Protocol;
using SE2Core;

namespace SE2.TestFramework.Agent.Game;

/// <summary>
/// A new grid from one block. Server tick. Verified against 4.1.1.97 by decompile:
///   GridBuilder (Game2.Simulation, Utils) takes the empty grid from the session's IGridPrefabProvider, adds the block's
///   prefab as a child and spawns it with IEntitySpawner. No blueprint, and no collision, PCU or progression checks.
/// </summary>
internal static partial class Building
{
    public static Entity NewGrid(Session server, GridCreateParams p)
    {
        Entry type = Type(p.Block);
        if (type.Block.OccupiedGridCellsGroups.IsDefaultOrEmpty)
            throw new RpcException(ErrorCodes.InvalidParams, $"{type.Names.Name} takes up no cells, so it can't be placed.");
        var builder = new GridBuilder(server);
        builder.SetPosition(World.ToVector3D(p.Position));
        builder.SetMotionType(p.Static ? BodyArgs.Motion.Static : BodyArgs.Motion.Dynamic);
        if (!string.IsNullOrWhiteSpace(p.Name))
            builder.SetName(p.Name);
        builder.AddBlock(Vector3I.Zero, IntegerOrientation.Identity, type.Prefab);
        Entity grid = builder.BuildOne();
        Log.Write($"grids.create: {type.Names.Name} at {p.Position}, grid {grid.DEntity}");
        return grid;
    }

    /// <summary>In the scene, and the block has reached the grid's block storage.</summary>
    public static bool IsBuilt(Session server, Entity grid) =>
        World.InScene(server, grid) && World.Find<CubeGridComponent>(grid) is { } g && g.CubeBlockStorage.CubeBlockCount > 0;

    /// <summary>The block definitions that can be placed, and those that only the client's half of a block uses.</summary>
    public static (HashSet<Guid> Placeable, HashSet<Guid> ClientOnly) Placeable()
    {
        var placeable = Catalogue().Where(e => !e.Block.OccupiedGridCellsGroups.IsDefaultOrEmpty).Select(e => e.Block.Guid).ToHashSet();
        var client = new HashSet<Guid>();
        foreach (PrefabBindingDefinition pair in Singleton<DefinitionManager>.Instance.GetDefinitionsOfTypeAndDescendants<PrefabBindingDefinition>())
            client.Add(pair.ClientPrefab);
        var clientOnly = new HashSet<Guid>();
        foreach (var (composite, prefab) in Singleton<DefinitionManager>.Instance.GetPostProcessor<DefaultPrefabsPostProcessor>().DefaultPrefabs)
            if (client.Contains(prefab.Guid) && composite.TryGetDefinition<CubeBlockComponent, CubeBlockDefinition>() is { } block && !placeable.Contains(block.Guid))
                clientOnly.Add(block.Guid);
        return (placeable, clientOnly);
    }
}
