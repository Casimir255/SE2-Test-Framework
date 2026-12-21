using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Agent.Game;

/// <summary>Building and damage (see Building.cs).</summary>
internal static partial class AgentMethods
{
    private const string NotSettled = "The simulation is paused or very slow, so the grid may not have caught up with the change yet.";

    private static void RegisterBuilding(RpcServer rpc)
    {
        rpc.Register(Methods.BlocksTypes, (req, _) => Guarded(Hooks.BlocksTypes, async () =>
        {
            var p = req.Params == null ? new BlockTypesParams() : req.ParamsAs<BlockTypesParams>();
            Check(p.Limit < 1 ? "limit must be at least 1." : null);
            return await Dispatch.OnServerTick(() => Building.Types(p));
        }));

        rpc.Register(Methods.BlocksPlace, (req, _) => Guarded(Hooks.BlocksPlace, async () =>
        {
            var p = req.ParamsAs<BlockPlaceParams>();
            Check(p.Validate());
            var placed = await Dispatch.OnServerTick(() => Building.Place(Server(), p));
            bool settled = await SettleAsync();
            var result = await Dispatch.OnServerTick(() => Building.PlacedBlock(Server(), placed));
            return settled ? result : result with { Note = NotSettled };
        }));

        rpc.Register(Methods.BlocksRemove, (req, _) => Guarded(Hooks.BlocksRemove, async () =>
        {
            var p = req.ParamsAs<BlockRef>();
            Check(p.Validate());
            var (result, before) = await Dispatch.OnServerTick(() => Building.Remove(Server(), p));
            bool settled = await SettleAsync();
            var grid = await Dispatch.OnServerTick(() => Building.Aftermath(Server(), before));
            return result with { Grid = grid, Note = settled ? null : NotSettled };
        }));

        rpc.Register(Methods.BlocksDamage, (req, _) => Guarded(Hooks.BlocksDamage, async () =>
        {
            var p = req.ParamsAs<BlockDamageParams>();
            Check(p.ValidateDamage());
            var (result, before) = await Dispatch.OnServerTick(() => Building.Damage(Server(), p));
            bool settled = await SettleAsync();
            var grid = await Dispatch.OnServerTick(() => Building.Aftermath(Server(), before));
            if (!result.Destroyed && grid.SplitOff.Count == 0)
                return result;
            return result with { Grid = grid, Note = settled ? null : NotSettled };
        }));

        rpc.Register(Methods.BlocksRepair, (req, _) => Guarded(Hooks.BlocksRepair, async () =>
        {
            var p = req.ParamsAs<BlockRepairParams>();
            Check(p.ValidateRepair());
            return await Dispatch.OnServerTick(() => Building.Repair(Server(), p));
        }));

        rpc.Register(Methods.GridsVelocity, (req, _) => Guarded(Hooks.GridsVelocity, async () =>
        {
            var p = req.ParamsAs<GridVelocityParams>();
            Check(p.Validate());
            return await Dispatch.OnServerTick(() => Building.Velocity(Server(), p));
        }));

        rpc.Register(Methods.GridsStatic, (req, _) => Guarded(Hooks.GridsStatic, async () =>
        {
            var p = req.ParamsAs<GridStaticParams>();
            Check(p.Validate());
            return await Dispatch.OnServerTick(() => Building.Static(Server(), p));
        }));
    }
}
