using Keen.Game2.Client.GameSystems.Blueprints;
using Keen.Game2.Simulation.GameSystems.Blueprints;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Services.Data;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Filesystem.StorageManagers;
using Keen.VRage.Library.Mathematics;
using SE2.TestFramework.Protocol;
using Keen.VRage.DCS.Builders;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Threading;
using SE2Core;
using BclTask = System.Threading.Tasks.Task;
using KeenTask = Keen.VRage.Library.Threading.Task;

namespace SE2.TestFramework.Agent.Game;

/// <summary>
/// Blueprint load, paste and save. Verified against 4.1.1.97 by decompile:
///   Blueprints are AppData storage containers of BlueprintMetadata, folder = container id
///   (%APPDATA%\SpaceEngineers2\AppData\Blueprints\&lt;id&gt;). The CLIENT session's external service
///   IBlueprints (BlueprintSystemComponent.ConfigureSession, non-server sessions only) loads them:
///   TryLoadAsync(new BlueprintId(new ContainerId(id), null), lifetime) -> Blueprint.TryLoadGridAsync(lifetime)
///   -> BlueprintEntityBundle.Bundle (Keen Tasks: run as Keen async methods, started with SkipWait).
///   Paste: as BlockPlacerNetworkStories.PlaceStandalone does - clone the bundle, TransformInvBundle(root0)
///   then TransformBundle(target) (only root builders move; children stay parent-relative) - then spawn on
///   the SERVER session with IEntitySpawner.SpawnBundle (the creative path of the game's SpawnBundle;
///   cookbook: works from a Scene.Tick hook). This skips the game's PCU, collision and survival-projection
///   checks on purpose: tests want the grid, built, where they asked.
///   Save: GridSerializationExtensions.SerializeGridToBundle on the server (what BlueprintHelpers.SerializeGrid
///   runs), then IBlueprints.CreateAsync(name) -> BlueprintWriter.UpdateGridData -> CommitAsync on the client
///   (BlueprintCreationToolComponent.CreateBlueprintFromGridAsync, minus the screenshot).
/// </summary>
internal static class Blueprints
{
    private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(60);

    private static IBlueprints Service(Session client) =>
        client.ExternalServices.Get<IBlueprints>()
        ?? throw new RpcException(ErrorCodes.FeatureUnavailable, "The client session has no IBlueprints service.");

    // ---------------- load (client) ----------------

    /// <summary>
    /// <paramref name="workshopItem"/>: for a Workshop blueprint, only as WorldSetup.FindBlueprintAsync returns it (downloaded);
    /// the game would download any other.
    /// </summary>
    public static async System.Threading.Tasks.Task<EntityBundle> LoadAsync(string key, UGCItemId? workshopItem = null)
    {
        var tcs = new System.Threading.Tasks.TaskCompletionSource<EntityBundle>(TaskCreationOptions.RunContinuationsAsynchronously);
        await Dispatch.OnClientTick(() =>
        {
            Session client = Sessions.Client ?? throw new RpcException(ErrorCodes.NoWorldLoaded, "No client session.");
            LoadKeen(Service(client), key, workshopItem, client.Lifetime, tcs).SkipWait();
            return true;
        });
        return await WithTimeout(tcs.Task, $"loading blueprint '{key}'");
    }

    private static async KeenTask LoadKeen(IBlueprints blueprints, string key, UGCItemId? workshopItem, object lifetime, System.Threading.Tasks.TaskCompletionSource<EntityBundle> tcs)
    {
        try
        {
            await KeenTask.SetLifetime(lifetime);
            Blueprint? bp = await blueprints.TryLoadAsync(new BlueprintId(new ContainerId(key), workshopItem), lifetime);
            if (bp == null)
            {
                tcs.TrySetException(new RpcException(ErrorCodes.NotFound, $"No blueprint '{key}'. See blueprints.list."));
                return;
            }
            BlueprintEntityBundle? grid = await bp.TryLoadGridAsync(lifetime);
            if (grid == null)
                tcs.TrySetException(new RpcException(ErrorCodes.InternalError, $"Blueprint '{key}' failed to load (see the game log)."));
            else
                tcs.TrySetResult(grid.Bundle);
        }
        catch (Exception ex)
        {
            tcs.TrySetException(ex is RpcException ? ex : new RpcException(ErrorCodes.InternalError, $"Loading blueprint '{key}' failed: {ex.Message}"));
        }
    }

    // ---------------- paste (server) ----------------

    /// <summary>Server tick. Returns the spawned top-level grids (root first).</summary>
    public static (List<Entity> Grids, string? Note) Paste(Session server, EntityBundle source, Vector3D position, Quaternion rotation, string? name)
    {
        if (source.Roots < 1)
            throw new RpcException(ErrorCodes.InvalidParams, "The blueprint has no grids.");
        EntityBundle copy = source.CloneBundle();
        WorldTransform root0 = copy.RootBuilders[0].OB<WorldTransformComponent, WorldTransformComponentObjectBuilder>().Transform;
        copy.TransformInvBundle(root0);
        copy.TransformBundle(new WorldTransform(position, rotation));

        Entity[] spawned = server.Get<IEntitySpawner>().SpawnBundle(copy);
        var grids = new List<Entity>();
        foreach (Entity e in spawned)
            if (World.IsGrid(e) && !e.Data.Has<EntityParentData>())
                grids.Add(e);
        if (grids.Count == 0)
            throw new RpcException(ErrorCodes.InternalError, $"Spawned {spawned.Length} entities but no grid.");

        string? note = null;
        if (!string.IsNullOrWhiteSpace(name) && World.Find<CubeGridComponent>(grids[0]) is { } cg)
        {
            // The grid exists by now: a failed rename is a note, not an error (a retry would paste twice).
            try { cg.DisplayName = name; }
            catch (Exception ex) { note = $"Spawned, but renaming failed: {ex.Message}"; }
        }
        Log.Write($"grids.spawn: blueprint pasted at {position}, {spawned.Length} entities, {grids.Count} grid(s), root {grids[0].DEntity}");
        return (grids, note);
    }

    // ---------------- save (server, then client) ----------------

    /// <summary>Server tick: the grid and everything connected to it, as a blueprint bundle.</summary>
    public static EntityBundle Serialize(Session server, Entity gridEntity)
    {
        var grid = World.Find<CubeGridComponent>(gridEntity)
            ?? throw new RpcException(ErrorCodes.InvalidParams, "Only grids can be saved as blueprints.");
        var result = GridSerializationExtensions.SerializeGridToBundle(grid, null, server);
        return result?.Item1 ?? throw new RpcException(ErrorCodes.InternalError, "The game could not serialize that grid.");
    }

    public static async System.Threading.Tasks.Task<string> SaveAsync(EntityBundle bundle, string name)
    {
        var tcs = new System.Threading.Tasks.TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        await Dispatch.OnClientTick(() =>
        {
            Session client = Sessions.Client ?? throw new RpcException(ErrorCodes.NoWorldLoaded, "No client session.");
            SaveKeen(Service(client), bundle, name, client.Lifetime, tcs).SkipWait();
            return true;
        });
        return await WithTimeout(tcs.Task, $"saving blueprint '{name}'");
    }

    private static async KeenTask SaveKeen(IBlueprints blueprints, EntityBundle bundle, string name, object lifetime, System.Threading.Tasks.TaskCompletionSource<string> tcs)
    {
        try
        {
            await KeenTask.SetLifetime(lifetime);
            BlueprintWriter writer = await blueprints.CreateAsync(name);
            await writer.UpdateGridData(new BlueprintEntityBundle(bundle));
            await writer.CommitAsync();
            Log.Write($"blueprints.create: saved '{name}' as {writer.Blueprint.Id}");
            tcs.TrySetResult(writer.Blueprint.Id.ToString());
        }
        catch (Exception ex)
        {
            tcs.TrySetException(new RpcException(ErrorCodes.InternalError, $"Saving blueprint '{name}' failed: {ex.Message}"));
        }
    }

    internal static async System.Threading.Tasks.Task<T> WithTimeout<T>(System.Threading.Tasks.Task<T> task, string what, TimeSpan? timeout = null)
    {
        // Leaving the world cancels the Keen task without completing ours, so watch for that too.
        TimeSpan limit = timeout ?? LoadTimeout;
        var until = DateTime.UtcNow + limit;
        while (await BclTask.WhenAny(task, BclTask.Delay(500)) != task)
        {
            if (!Sessions.WorldLoaded)
                throw new RpcException(ErrorCodes.NoWorldLoaded, $"The world was unloaded while {what}.");
            if (DateTime.UtcNow > until)
                throw new RpcException(ErrorCodes.EngineTimeout, $"Timed out {what} after {limit.TotalSeconds:0}s.");
        }
        return await task;
    }
}
