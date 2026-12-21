using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Agent.Game;

/// <summary>M3 methods: gravity, rays, planets, terrain and air. All of them only read.</summary>
internal static partial class AgentMethods
{
    private static void RegisterEnvironment(RpcServer rpc)
    {
        rpc.Register(Methods.EnvGravity, (req, _) => Guarded(Hooks.EnvGravity, async () =>
        {
            var p = req.ParamsAs<EnvPlaceParams>();
            Check(p.Validate());
            return await Dispatch.OnServerTick(() => Surroundings.Gravity(Server(), p));
        }));

        rpc.Register(Methods.EnvRaycast, (req, _) => Guarded(Hooks.EnvRaycast, async () =>
        {
            var p = req.ParamsAs<EnvRaycastParams>();
            Check(p.Validate());
            return await Dispatch.OnServerTick(() => Surroundings.Raycast(Server(), p));
        }));

        rpc.Register(Methods.EnvPlanets, (_, _) => Guarded(Hooks.EnvPlanets, async () =>
            await Dispatch.OnServerTick(() => Surroundings.Planets(Server()))));

        rpc.Register(Methods.EnvSurface, (req, _) => Guarded(Hooks.EnvSurface, async () =>
        {
            var p = req.ParamsAs<EnvPlaceParams>();
            Check(p.Validate());
            return await Surroundings.SurfaceAsync(p);
        }));

        rpc.Register(Methods.EnvAir, (req, _) => Guarded(Hooks.EnvAir, async () =>
        {
            string? who = req.ParamsAs<EnvAirParams>().Entity;
            return await Dispatch.OnServerTick(() => Surroundings.Air(Server(), who));
        }));
    }
}
