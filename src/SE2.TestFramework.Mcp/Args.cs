using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Mcp;

/// <summary>Turns tool arguments into the protocol's types. Problems are ToolExceptions or FormatExceptions.</summary>
internal static class Args
{
    // Shared descriptions. Short, because they are repeated in every tool's schema.
    public const string Grid = "Grid selector, e.g. name:Blue Ship";
    public const string Block = "Block id, or its grid's selector with cell or name";
    public const string Cell = "The block at this cell of the grid, \"x,y,z\"";
    public const string Name = "The block with this name on the grid";
    public const string Character = "Character selector (default: the local player's)";
    public const string Limit = "Most entries (default 50)";

    /// <summary>"x,y,z". Null stays null.</summary>
    public static Vec3? Vector(string? text, string name)
    {
        if (text == null)
            return null;
        Vec3 v;
        try { v = Vec3.Parse(text); }
        catch (FormatException) { throw new ToolException($"{name} must be three numbers \"x,y,z\", e.g. \"0,100.5,-20\", but got '{text}'."); }
        return EnvironmentMath.IsFinite(v) ? v : throw new ToolException($"{name} must be finite numbers, but got '{text}'.");
    }

    public static string Selector(string text) => EntitySelector.Parse(text).ToString();

    public static string? OptionalSelector(string? text) => text == null ? null : Selector(text);

    /// <summary>With a cell or name the selector is the grid, without them it is the block itself.</summary>
    public static BlockRef BlockRef(string block, string? cell, string? name)
    {
        var selector = EntitySelector.Parse(block);
        var r = cell != null || name != null
            ? new BlockRef { Grid = selector.ToString(), Cell = CellOf(cell), Name = name }
            : selector.Kind == SelectorKind.Id ? new BlockRef { Block = selector.ToString() }
            : throw new ToolException($"{selector} is not a block's id. If it is a grid, add cell or name.");
        return r.Validate() is { } problem ? throw new ToolException(problem) : r;
    }

    /// <summary>With a cell or name the selector is the grid, without them the character or block itself.</summary>
    public static InventoryTarget Target(string target, string? cell, string? name, int? index) => cell != null || name != null
        ? new InventoryTarget { Grid = Selector(target), Cell = CellOf(cell), Name = name, Index = index }
        : new InventoryTarget { Entity = Selector(target), Index = index };

    public static int[]? CellOf(string? text) => text == null ? null : Protocol.BlockRef.ParseCell(text);

    public static int Limited(int limit) => limit is >= 1 and <= 1000 ? limit : throw new ToolException("limit must be 1 to 1000.");

    public static int Milliseconds(double seconds, string name) =>
        seconds is >= 0.001 and <= 600 ? (int)(seconds * 1000) : throw new ToolException($"{name} must be more than 0 and at most 600.");
}
