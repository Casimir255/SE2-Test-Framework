using System.CommandLine;
using System.Globalization;
using SE2.TestFramework.Protocol;
using static SE2.TestFramework.Cli.CommandLine;

namespace SE2.TestFramework.Cli;

/// <summary>Turns the item and inventory commands' arguments into requests. Problems are FormatExceptions (usage errors).</summary>
internal static class InventoryArgs
{
    public const string TargetHelp = "player:local, a player's name, a character or block id, or a grid with --cell or --name";

    public static readonly Option<double?> Limit = Number("--limit", "n", "Most items to list (default 200)");

    public static readonly Option<int[]?> Cell = CommandLine.Cell("--cell", "The block at this cell of the target grid");
    public static readonly Option<string> Name = Text("--name", "block name", "The block with this name on the target grid");
    public static readonly Option<double?> Index = Number("--index", "n", "Which of its inventories, from 0");

    public static readonly Option<string> To = Text("--to", "target", "Where the items go (required)");
    public static readonly Option<int[]?> ToCell = CommandLine.Cell("--to-cell", "The block at this cell of the --to grid");
    public static readonly Option<string> ToName = Text("--to-name", "block name", "The block with this name on the --to grid");
    public static readonly Option<double?> ToIndex = Number("--to-index", "n", "Which of the --to inventories, from 0");

    public static readonly Option<string> Item = Text("--item", "item", "Stable name, display name or GUID");
    public static readonly Option<string> Amount = Text("--amount", "n", "How many");
    public static readonly Option<string> AmountOrAll = Text("--amount", "n|all", "How many");
    public static readonly Option<bool> Everything = Flag("--everything", "Empty it, instead of --item and --amount");
    public static readonly Option<bool> Conveyors = Flag("--conveyors", "Move only where conveyors connect the two");
    public static readonly Option<bool> AllOrNothing = Flag("--all-or-nothing", "Fail instead of doing less than asked");

    public static ItemsTypesParams Items(ParseResult args) => new()
    {
        NameContains = args.Words() is { Count: > 0 } words ? string.Join(' ', words) : null,
        Limit = args.Whole(Limit, 1) ?? 200,
    };

    public static InventoryTarget Get(ParseResult args)
    {
        InventoryTarget target = Source(args);
        return target.ValidateTarget() is { } problem ? throw new FormatException(problem) : target;
    }

    public static InventoryAddParams Add(ParseResult args)
    {
        var p = new InventoryAddParams
        {
            Target = Source(args),
            Item = args.GetValue(Item) ?? throw new FormatException("inventory add needs --item <item>."),
            Amount = ReadAmount(args, "add", Amount)!.Value,
            AllOrNothing = args.GetValue(AllOrNothing),
        };
        return p.Validate() is { } problem ? throw new FormatException(problem) : p;
    }

    public static InventoryRemoveParams Remove(ParseResult args)
    {
        bool everything = args.GetValue(Everything);
        var p = new InventoryRemoveParams
        {
            Target = Source(args),
            Item = args.GetValue(Item) ?? (everything ? null : throw new FormatException("inventory remove needs --item <item>, or --everything.")),
            Amount = everything && args.GetValue(AmountOrAll) == null ? null : ReadAmount(args, "remove", AmountOrAll),
            Everything = everything,
            AllOrNothing = args.GetValue(AllOrNothing),
        };
        return p.Validate() is { } problem ? throw new FormatException(problem) : p;
    }

    public static InventoryMoveParams Move(ParseResult args)
    {
        var p = new InventoryMoveParams
        {
            From = Source(args),
            To = Target(args.GetValue(To) ?? throw new FormatException("inventory move needs --to <target>."), args, ToCell, ToName, ToIndex),
            Item = args.GetValue(Item) ?? throw new FormatException("inventory move needs --item <item>."),
            Amount = ReadAmount(args, "move", AmountOrAll),
            Conveyors = args.GetValue(Conveyors),
            AllOrNothing = args.GetValue(AllOrNothing),
        };
        return p.Validate() is { } problem ? throw new FormatException(problem) : p;
    }

    private static InventoryTarget Source(ParseResult args) =>
        Target(string.Join(' ', args.Words()), args, Cell, Name, Index);

    /// <summary>With a cell or block name the selector is the grid, without them it is the character or block itself.</summary>
    private static InventoryTarget Target(string text, ParseResult args, Option<int[]?> cellOption, Option<string> nameOption, Option<double?> indexOption)
    {
        string selector = Selector([text], "inventory needs a target: player:local, a character or block id, or a grid with --cell x,y,z or --name <block name>.");
        int[]? cell = args.CellValue(cellOption);
        string? name = args.GetValue(nameOption);
        int? index = args.Whole(indexOption, 0);
        return cell != null || name != null
            ? new InventoryTarget { Grid = selector, Cell = cell, Name = name, Index = index }
            : new InventoryTarget { Entity = selector, Index = index };
    }

    /// <summary>Null means all. It has to be said, so a forgotten --amount can't empty an inventory.</summary>
    private static double? ReadAmount(ParseResult args, string action, Option<string> option)
    {
        bool allowAll = option == AmountOrAll;
        string text = args.GetValue(option) ?? throw new FormatException($"inventory {action} needs --amount <n>{(allowAll ? " or --amount all" : "")}.");
        if (allowAll && text.Equals("all", StringComparison.OrdinalIgnoreCase))
            return null;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double n)
            ? n : throw new FormatException($"--amount: '{text}' is not a number.");
    }
}
