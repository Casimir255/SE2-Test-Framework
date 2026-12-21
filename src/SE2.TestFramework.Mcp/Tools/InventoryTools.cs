using System.ComponentModel;
using ModelContextProtocol.Server;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Mcp.Tools;

public enum InventoryAction { Add, Remove, Move }

/// <summary>What characters and blocks carry.</summary>
internal sealed class InventoryTools(GameSession game)
{
    private const string Target = "player:local, a player's name, a character or block id, or a grid with cell or name";

    [McpServerTool(Name = "inventory_get", ReadOnly = true)]
    [Description("A character's or block's inventories, their items and mass.")]
    public async Task<string> Get(
        [Description(Target)] string target,
        [Description(Args.Cell)] string? cell = null,
        [Description(Args.Name)] string? name = null,
        [Description("Only this inventory, from 0")] int? index = null,
        CancellationToken ct = default)
    {
        InventoryTarget t = Args.Target(target, cell, name, index);
        using var client = game.Connect();
        return Reply.Json(await client.GetInventoryAsync(t, ct));
    }

    [McpServerTool(Name = "inventory_change", Destructive = true)]
    [ChangesWorld]
    [Description("Adds items from nothing, removes items, or moves them to another inventory at any distance. Check the result's amount: it can be less than asked.")]
    public async Task<string> Change(
        [Description("move needs to")] InventoryAction action,
        [Description(Target)] string target,
        [Description("Item name from catalog")] string? item = null,
        [Description("Units. Required unless all or everything")] double? amount = null,
        [Description("remove, move: all of the item")] bool all = false,
        [Description("remove: every item there is, without item")] bool everything = false,
        [Description(Args.Cell)] string? cell = null,
        [Description(Args.Name)] string? name = null,
        [Description("Which of its inventories, from 0")] int? index = null,
        [Description("move: where to, like target")] string? to = null,
        [Description("Like cell, for to")] string? toCell = null,
        [Description("Like name, for to")] string? toName = null,
        [Description("Like index, for to")] int? toIndex = null,
        [Description("move: only where conveyors connect the two")] bool conveyors = false,
        [Description("Fail instead of doing less than asked")] bool allOrNothing = false,
        CancellationToken ct = default)
    {
        InventoryTarget at = Args.Target(target, cell, name, index);
        if (action != InventoryAction.Move && ((to ?? toCell ?? toName) != null || toIndex != null || conveyors))
            throw new ToolException("to and conveyors only go with move.");
        if (action == InventoryAction.Move && to == null)
            throw new ToolException("move needs to.");
        if (action == InventoryAction.Add && (amount == null || all))
            throw new ToolException("add needs an amount.");
        if (everything)
        {
            if (action != InventoryAction.Remove || all)
                throw new ToolException("everything only goes with remove, and not with all.");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(item))
                throw new ToolException("Give an item (catalog lists them).");
            // Said, not assumed, so a forgotten amount can't empty an inventory.
            if ((amount != null) == all)
                throw new ToolException("Give either amount, or all for all of the item.");
        }

        using var client = game.Connect();
        return Reply.Json(await (action switch
        {
            InventoryAction.Add => client.AddItemsAsync(new InventoryAddParams { Target = at, Item = item!, Amount = amount!.Value, AllOrNothing = allOrNothing }, ct),
            InventoryAction.Remove => client.RemoveItemsAsync(new InventoryRemoveParams { Target = at, Item = item, Amount = amount, Everything = everything, AllOrNothing = allOrNothing }, ct),
            _ => client.MoveItemsAsync(new InventoryMoveParams
            {
                From = at,
                To = Args.Target(to!, toCell, toName, toIndex),
                Item = item!,
                Amount = amount,
                Conveyors = conveyors,
                AllOrNothing = allOrNothing,
            }, ct),
        }));
    }
}
