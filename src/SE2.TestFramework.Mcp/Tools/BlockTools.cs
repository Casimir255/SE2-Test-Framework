using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Mcp.Tools;

public enum HealthAction { Damage, Repair }

/// <summary>The blocks of a grid.</summary>
internal sealed class BlockTools(GameSession game)
{
    [McpServerTool(Name = "blocks_list", ReadOnly = true)]
    [Description("A grid's blocks: id, type, cell, health (0..1), on or off, name. Attached subgrids are grids of their own.")]
    public async Task<string> List(
        [Description(Args.Grid)] string grid,
        [Description("Part of the block type")] string? type = null,
        [Description("Part of the block's name")] string? name = null,
        [Description(Args.Limit)] int limit = 50,
        CancellationToken ct = default)
    {
        var query = new BlocksListParams { Grid = Args.Selector(grid), TypeContains = type, NameContains = name, Limit = Args.Limited(limit) };
        using var client = game.Connect();
        var r = await client.ListBlocksAsync(query, ct);
        return Reply.Json(r, Reply.More(r.Blocks.Count, r.TotalMatched));
    }

    [McpServerTool(Name = "block_get", ReadOnly = true)]
    [Description("One block with its settings and what they accept.")]
    public async Task<string> Get(
        [Description(Args.Block)] string block,
        [Description(Args.Cell)] string? cell = null,
        [Description(Args.Name)] string? name = null,
        CancellationToken ct = default)
    {
        BlockRef r = Args.BlockRef(block, cell, name);
        using var client = game.Connect();
        return Reply.Json(await client.GetBlockAsync(r, ct));
    }

    [McpServerTool(Name = "block_set", Destructive = false, Idempotent = true)]
    [ChangesWorld]
    [Description("Switches a block, renames it or changes its settings.")]
    public async Task<string> Set(
        [Description(Args.Block)] string block,
        [Description(Args.Cell)] string? cell = null,
        [Description(Args.Name)] string? name = null,
        [Description("Switch it on or off")] bool? on = null,
        [Description("New name")] string? rename = null,
        [Description("Settings as block_get names them, e.g. {\"ResourceContainerComponent.Mode\": \"Discharge\"}")] Dictionary<string, JsonElement>? settings = null,
        CancellationToken ct = default)
    {
        BlockRef r = Args.BlockRef(block, cell, name);
        if (on == null && rename == null && settings is not { Count: > 0 })
            throw new ToolException("Nothing to set: give on, rename or settings.");
        var set = new BlockSetParams
        {
            Block = r.Block,
            Grid = r.Grid,
            Cell = r.Cell,
            Name = r.Name,
            Enabled = on,
            CustomName = rename,
            Settings = settings is { Count: > 0 } ? settings.ToDictionary(s => s.Key, s => (object?)s.Value) : null,
        };
        if (set.ValidateChange() is { } problem)
            throw new ToolException(problem);
        using var client = game.Connect();
        return Reply.Json(await client.SetBlockAsync(set, ct));
    }

    [McpServerTool(Name = "block_place", Destructive = false)]
    [ChangesWorld]
    [Description("Adds a finished block to a grid, no items needed.")]
    public async Task<string> Place(
        [Description(Args.Grid)] string grid,
        [Description("Block type from catalog")] string type,
        [Description("Its first occupied cell \"x,y,z\" on the grid's axes: x right, y up, z backward. A cell is 0.25 m; larger blocks extend towards +")] string cell,
        [Description("Where its front points on the grid: forward (default), backward, left, right, up, down")] string? forward = null,
        [Description("Where its top points (default up)")] string? up = null,
        [Description("Skip the game's checks: attached, nothing in the way, limits")] bool skipChecks = false,
        CancellationToken ct = default)
    {
        var place = new BlockPlaceParams { Grid = Args.Selector(grid), Type = type, Cell = Args.CellOf(cell), Forward = forward, Up = up, SkipChecks = skipChecks };
        using var client = game.Connect();
        return Reply.Json(await client.PlaceBlockAsync(place, ct));
    }

    [McpServerTool(Name = "block_remove", Destructive = true)]
    [ChangesWorld]
    [Description("Removes a block. Says what is left of the grid and what split off.")]
    public async Task<string> Remove(
        [Description(Args.Block)] string block,
        [Description(Args.Cell)] string? cell = null,
        [Description(Args.Name)] string? name = null,
        CancellationToken ct = default)
    {
        BlockRef r = Args.BlockRef(block, cell, name);
        using var client = game.Connect();
        return Reply.Json(await client.RemoveBlockAsync(r, ct));
    }

    [McpServerTool(Name = "block_health", Destructive = true)]
    [ChangesWorld]
    [Description("Damages a block, or repairs and finishes it without items. A damaged block can come loose as a new grid with new ids.")]
    public async Task<string> Health(
        [Description("damage needs fraction or amount")] HealthAction action,
        [Description(Args.Block)] string block,
        [Description(Args.Cell)] string? cell = null,
        [Description(Args.Name)] string? name = null,
        [Description("Share of the whole block, above 0 up to 1 (repair's default: everything)")] double? fraction = null,
        [Description("damage: health points instead of fraction")] double? amount = null,
        CancellationToken ct = default)
    {
        BlockRef r = Args.BlockRef(block, cell, name);
        if (action == HealthAction.Repair && amount != null)
            throw new ToolException("repair takes fraction, not amount.");
        using var client = game.Connect();
        return action == HealthAction.Damage
            ? Reply.Json(await client.DamageBlockAsync(new BlockDamageParams { Block = r.Block, Grid = r.Grid, Cell = r.Cell, Name = r.Name, Amount = amount, Fraction = fraction }, ct))
            : Reply.Json(await client.RepairBlockAsync(new BlockRepairParams { Block = r.Block, Grid = r.Grid, Cell = r.Cell, Name = r.Name, Ratio = fraction }, ct));
    }
}
