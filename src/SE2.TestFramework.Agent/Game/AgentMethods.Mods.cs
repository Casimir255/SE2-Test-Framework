using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Agent.Game;

/// <summary>Checking a content mod in the loaded world (see ModDefinitions.cs and Building.NewGrid.cs).</summary>
internal static partial class AgentMethods
{
    private static void RegisterMods(RpcServer rpc)
    {
        rpc.Register(Methods.ModsCheck, (req, _) => Guarded(Hooks.ModsCheck, async () =>
        {
            var p = req.ParamsAs<ModsCheckParams>();
            Check(p.Validate());
            var result = await Dispatch.OnServerTick(() => ModDefinitions.Check(p));
            ErrorsSinceResult logged = PluginMonitor.Buffer.Errors(new ErrorsSinceParams());
            return result with
            {
                Errors = ModMentions.Of(logged.Errors, p),
                Warning = !Hooks.GameLog.On ? $"The agent can't watch the game log on this build: {Hooks.GameLog.OffReason}"
                    : logged.Dropped ? "The game logged so many errors that the oldest are gone." : null,
            };
        }));

        rpc.Register(Methods.GridsCreate, (req, _) => Guarded(Hooks.GridsCreate, async () =>
        {
            var p = req.ParamsAs<GridCreateParams>();
            Check(p.Validate());
            Entity grid = await Dispatch.OnServerTick(() => Building.NewGrid(Server(), p));
            // The block gets to its grid's storage on a later grid job.
            for (int i = 0; ; i++)
            {
                var info = await Dispatch.OnServerTick(() => Building.IsBuilt(Server(), grid) ? World.Describe(grid, full: true, includeComponents: false) : null);
                if (info != null)
                    return new SpawnResult { Grids = [info] };
                if (i >= 50)
                    throw new RpcException(ErrorCodes.EngineTimeout, "Created, but the grid or its block did not appear in the world (is the simulation paused?).");
                await Task.Delay(100);
            }
        }));
    }
}
