using Keen.VRage.Core.Game.Systems;
using SE2.TestFramework.Protocol;
using SE2Core;

namespace SE2.TestFramework.Agent.Game;

internal static partial class AgentMethods
{
    private static void RegisterGrids(RpcServer rpc)
    {
        rpc.Register(Methods.BlueprintsList, (_, _) => Guarded(Hooks.BlueprintsList,
            async () => await WorldSetup.ListBlueprintsAsync(), needsWorld: false));

        rpc.Register(Methods.GridsSpawn, (req, _) => Guarded(Hooks.GridsSpawn, async () =>
        {
            if (req.Params == null)
                throw new RpcException(ErrorCodes.InvalidParams, "blueprint and position are required.");
            var p = req.ParamsAs<SpawnParams>();
            if (string.IsNullOrWhiteSpace(p.Blueprint))
                throw new RpcException(ErrorCodes.InvalidParams, "blueprint is required (see blueprints.list).");

            var (key, workshopItem) = await WorldSetup.FindBlueprintAsync(p.Blueprint);
            var bundle = await Blueprints.LoadAsync(key, workshopItem);
            var pos = World.ToVector3D(p.Position);
            var rot = p.Orientation is { } q ? new Keen.VRage.Library.Mathematics.Quaternion((float)q.X, (float)q.Y, (float)q.Z, (float)q.W)
                : Keen.VRage.Library.Mathematics.Quaternion.Identity;
            var (grids, note) = await Dispatch.OnServerTick(() => Blueprints.Paste(Server(), bundle, pos, rot, p.Name));

            // Return once the grids are live in the server scene (normally the next tick).
            for (int i = 0; ; i++)
            {
                var infos = await Dispatch.OnServerTick(() =>
                {
                    Session server = Server();
                    return grids.All(g => World.InScene(server, g))
                        ? grids.Select(g => World.Describe(g, full: true, includeComponents: false)).ToList()
                        : null;
                });
                if (infos != null)
                    return new SpawnResult { Grids = infos, Note = note };
                if (i >= 50)
                    throw new RpcException(ErrorCodes.EngineTimeout, "Spawned, but the grid did not appear in the scene.");
                await Task.Delay(100);
            }
        }));

        rpc.Register(Methods.BlueprintsCreate, (req, _) => Guarded(Hooks.BlueprintsCreate, async () =>
        {
            var p = req.Params == null ? new BlueprintCreateParams() : req.ParamsAs<BlueprintCreateParams>();
            var sel = ParseSelector(p.Selector);
            if (string.IsNullOrWhiteSpace(p.Name) || p.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new RpcException(ErrorCodes.InvalidParams, "name is required and must be usable as a folder name.");
            if (SaveScanner.FindBlueprint(SaveScanner.ListBlueprints(SaveScanner.DefaultBlueprintsDir), p.Name) != null)
                throw new RpcException(ErrorCodes.InvalidParams, $"A blueprint named '{p.Name}' already exists; pick another name.");
            var bundle = await Dispatch.OnServerTick(() =>
            {
                Session server = Server();
                var e = World.Resolve(server, sel) ?? throw new RpcException(ErrorCodes.NotFound, $"No entity matches {sel}.");
                return Blueprints.Serialize(server, e);
            });
            string key = await Blueprints.SaveAsync(bundle, p.Name);
            return new BlueprintCreateResult { Key = key, Name = p.Name };
        }));
    }

    private static void RegisterWorlds(RpcServer rpc)
    {
        rpc.Register(Methods.WorldState, (_, _) => Guarded(Hooks.WorldState,
            () => Task.FromResult<object>(Worlds.State()), needsWorld: false));

        rpc.Register(Methods.WorldList, (_, _) => Guarded(Hooks.WorldList,
            () => Task.FromResult<object>(Worlds.List()), needsWorld: false));

        rpc.Register(Methods.WorldLoad, (req, _) => Guarded(Hooks.WorldLoad, async () =>
        {
            var p = req.Params == null ? new WorldLoadParams() : req.ParamsAs<WorldLoadParams>();
            if (string.IsNullOrWhiteSpace(p.Save))
                throw new RpcException(ErrorCodes.InvalidParams, "save is required (see world.list).");
            Check(p.Validate());
            var world = SaveScanner.Find(Worlds.List().Saves, p.Save)
                ?? throw new RpcException(ErrorCodes.NotFound, $"No save '{p.Save}'. See world.list.");
            return await LoadWorldAsync(world, p.Mode, p.Mods);
        }, needsWorld: false));

        rpc.Register(Methods.WorldCreate, (req, _) => Guarded(Hooks.WorldCreate, async () =>
        {
            var p = req.Params == null ? new WorldCreateParams() : req.ParamsAs<WorldCreateParams>();
            if (string.IsNullOrWhiteSpace(p.Scenario))
                throw new RpcException(ErrorCodes.InvalidParams, "scenario is required (see world.list).");
            Check(p.Validate());
            var world = SaveScanner.Find(Worlds.List().Scenarios, p.Scenario)
                ?? throw new RpcException(ErrorCodes.NotFound, $"No scenario '{p.Scenario}'. See world.list.");
            if (!string.IsNullOrWhiteSpace(p.Name))
                Log.Write($"world.create: name '{p.Name}' ignored (a fresh scenario is not saved by the agent).");
            return await LoadWorldAsync(world, p.Mode, p.Mods);
        }, needsWorld: false));

        rpc.Register(Methods.WorldUnload, (req, _) => Guarded(Hooks.WorldUnload,
            async () => await Worlds.UnloadAsync(req.Params != null && req.ParamsAs<WorldUnloadParams>().Force), needsWorld: false));
    }
}
