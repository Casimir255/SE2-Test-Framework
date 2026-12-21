using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Agent.Game;

/// <summary>M3 methods: flying ships, and the player's seat.</summary>
internal static partial class AgentMethods
{
    private static void RegisterShip(RpcServer rpc)
    {
        rpc.Register(Methods.ShipControl, (req, ct) => Guarded(Hooks.ShipControl, async () =>
        {
            var p = req.ParamsAs<ShipControlParams>();
            Check(p.Validate());
            return await Ships.ControlAsync(p, ct);
        }));

        rpc.Register(Methods.ShipStop, (req, _) => Guarded(Hooks.ShipStop, async () =>
        {
            string grid = GridParam(req.ParamsAs<ShipParams>().Grid);
            return await Dispatch.OnServerTick(() => Ships.Stop(Server(), grid));
        }));

        rpc.Register(Methods.ShipDampeners, (req, _) => Guarded(Hooks.ShipDampeners, async () =>
        {
            var p = req.ParamsAs<ShipDampenersParams>();
            string grid = GridParam(p.Grid);
            return await Dispatch.OnServerTick(() => Ships.Dampeners(Server(), grid, p.On));
        }));

        rpc.Register(Methods.ShipState, (req, _) => Guarded(Hooks.ShipState, async () =>
        {
            string grid = GridParam(req.ParamsAs<ShipParams>().Grid);
            return await Dispatch.OnServerTick(() => Ships.State(Server(), grid));
        }));

        rpc.Register(Methods.PlayerSit, (req, _) => Guarded(Hooks.PlayerSit, async () =>
        {
            var p = req.ParamsAs<BlockRef>();
            Check(p.Validate());
            await Ships.SitAsync(p);
            await SettleAsync();
            return await Dispatch.OnServerTick(() => World.DescribePlayer(Server()));
        }));

        rpc.Register(Methods.PlayerStand, (_, _) => Guarded(Hooks.PlayerStand, async () =>
        {
            await Ships.StandAsync();
            await SettleAsync(); // the game puts the character next to the seat a tick later
            return await Dispatch.OnServerTick(() => World.DescribePlayer(Server()));
        }));
    }

    private static string GridParam(string? grid)
    {
        Check(string.IsNullOrWhiteSpace(grid) ? "Give a grid." : null);
        return grid!;
    }
}
