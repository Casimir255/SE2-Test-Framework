using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Agent.Game;

/// <summary>M3 methods: items and inventories.</summary>
internal static partial class AgentMethods
{
    private const int MaxItemTypes = 10_000;

    private static void RegisterInventory(RpcServer rpc)
    {
        rpc.Register(Methods.ItemsTypes, (req, _) => Guarded(Hooks.ItemsTypes, async () =>
        {
            var p = req.Params == null ? new ItemsTypesParams() : req.ParamsAs<ItemsTypesParams>();
            if (p.Limit is <= 0 or > MaxItemTypes)
                throw new RpcException(ErrorCodes.InvalidParams, $"limit must be 1 to {MaxItemTypes}.");
            return await Dispatch.OnServerTick(() => Inventories.Types(p));
        }));

        rpc.Register(Methods.InventoryGet, (req, _) => Guarded(Hooks.InventoryGet, async () =>
        {
            var p = req.ParamsAs<InventoryTarget>();
            Check(p.ValidateTarget());
            return await Dispatch.OnServerTick(() => Inventories.Get(Server(), p));
        }));

        rpc.Register(Methods.InventoryAdd, (req, _) => Guarded(Hooks.InventoryAdd, async () =>
        {
            var p = req.ParamsAs<InventoryAddParams>();
            Check(p.Validate());
            return await Dispatch.OnServerTick(() => Inventories.Add(Server(), p));
        }));

        rpc.Register(Methods.InventoryRemove, (req, _) => Guarded(Hooks.InventoryRemove, async () =>
        {
            var p = req.ParamsAs<InventoryRemoveParams>();
            Check(p.Validate());
            return await Dispatch.OnServerTick(() => Inventories.Remove(Server(), p));
        }));

        rpc.Register(Methods.InventoryMove, (req, _) => Guarded(Hooks.InventoryMove, async () =>
        {
            var p = req.ParamsAs<InventoryMoveParams>();
            Check(p.Validate());
            var connected = p.Conveyors ? await Inventories.ConnectedAsync(p) : null;
            return await Dispatch.OnServerTick(() => Inventories.Move(Server(), p, connected));
        }));
    }

    private static void Check(string? problem)
    {
        if (problem != null)
            throw new RpcException(ErrorCodes.InvalidParams, problem);
    }
}
