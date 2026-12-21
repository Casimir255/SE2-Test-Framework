using Keen.VRage.DCS.Components;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Agent.Game;

/// <summary>M3 methods: blocks and power.</summary>
internal static partial class AgentMethods
{
    /// <summary>A switch reaches the resource system on the next ticks, and "working" follows from that.</summary>
    private const int SettleTicks = 5;
    /// <summary>Keeps one reply, built inside one tick, to a sane size.</summary>
    private const int MaxBlocks = 10_000;

    private static void RegisterM3(RpcServer rpc)
    {
        rpc.Register(Methods.BlocksList, (req, _) => Guarded(Hooks.BlocksList, async () =>
        {
            var p = req.ParamsAs<BlocksListParams>();
            if (p.Limit is <= 0 or > MaxBlocks)
                throw new RpcException(ErrorCodes.InvalidParams, $"limit must be 1 to {MaxBlocks}.");
            return await Dispatch.OnServerTick(() => Blocks.List(Server(), p));
        }));

        rpc.Register(Methods.BlocksGet, (req, _) => Guarded(Hooks.BlocksGet, async () =>
        {
            var p = req.ParamsAs<BlockRef>();
            if (p.Validate() is { } problem)
                throw new RpcException(ErrorCodes.InvalidParams, problem);
            return await Dispatch.OnServerTick(() => Blocks.Details(Blocks.Resolve(Server(), p)));
        }));

        rpc.Register(Methods.BlocksSet, (req, _) => Guarded(Hooks.BlocksSet, async () =>
        {
            var p = req.ParamsAs<BlockSetParams>();
            if (p.ValidateChange() is { } problem)
                throw new RpcException(ErrorCodes.InvalidParams, problem);
            // Read back by entity: the change may have renamed the block.
            Entity changed = await Dispatch.OnServerTick(() =>
            {
                var block = Blocks.Resolve(Server(), p);
                Blocks.Set(block, p);
                return block.Entity;
            });
            bool settled = await SettleAsync();
            var details = await Dispatch.OnServerTick(() => Blocks.Details(Blocks.StillThere(Server(), changed)));
            return settled ? details : details with { Note = "The simulation is paused or very slow, so \"working\" may be from before the change." };
        }));

        rpc.Register(Methods.GridsPower, (req, _) => Guarded(Hooks.GridsPower, async () =>
        {
            var p = req.ParamsAs<GridPowerParams>();
            if (p.On is not { } on)
                return await Dispatch.OnServerTick(() => Blocks.Power(Server(), p.Grid));
            await Dispatch.OnServerTick(() => { Blocks.SwitchGrid(Server(), p.Grid, on); return true; });
            bool settled = await SettleAsync();
            var result = await Dispatch.OnServerTick(() => Blocks.Power(Server(), p.Grid));
            return settled ? result : result with { Note = "The simulation is paused or very slow, so the totals may be from before the switch." };
        }));
    }

    /// <summary>Waits a few server ticks; false when they don't come (paused: nothing would change).</summary>
    private static async Task<bool> SettleAsync()
    {
        long goal = Sim.Ticks + SettleTicks;
        for (int i = 0; i < 100 && !Sim.Paused && Sim.Ticks < goal; i++)
            await Task.Delay(10);
        return Sim.Ticks >= goal;
    }
}
