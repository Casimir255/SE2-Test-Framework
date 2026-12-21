using System.CommandLine;
using SE2.TestFramework.Protocol;
using static SE2.TestFramework.Cli.CommandLine;

namespace SE2.TestFramework.Cli;

/// <summary>Turns the building, damage and grid motion commands' arguments into requests. Problems are FormatExceptions (usage errors).</summary>
internal static class BuildArgs
{
    public static readonly Option<double?> Limit = Number("--limit", "n", "Most block types to list (default 200)");

    public static readonly Option<string> Type = Text("--type", "block type", "Stable name, display name or GUID (see block types)");
    public static readonly Option<int[]?> Cell = CommandLine.Cell("--cell", "Where it goes: its first occupied cell on the grid");
    public static readonly Option<string> Forward = Text("--forward", "direction", "Where its front points on the grid: forward (default), backward, left, right, up, down");
    public static readonly Option<string> Up = Text("--up", "direction", "Where its top points on the grid (default up)");
    public static readonly Option<bool> SkipChecks = Flag("--skip-checks", "Skip the game's placement checks (attached, nothing in the way, limits)");

    public static readonly Option<double?> Amount = Number("--amount", "health", "Health points to take");
    public static readonly Option<double?> Fraction = Number("--fraction", "0..1", "Share of the maximum health to take");
    public static readonly Option<double?> Ratio = Number("--ratio", "0..1", "How much to repair (default: everything)");

    public static readonly Option<Vec3?> Linear = Vector("--linear", "Set the velocity: world space, m/s");
    public static readonly Option<Vec3?> Angular = Vector("--angular", "Set the turn rate: world space, rad/s around each axis");

    public static BlockTypesParams Types(ParseResult args) => new()
    {
        NameContains = args.Words() is { Count: > 0 } words ? string.Join(' ', words) : null,
        Limit = args.Whole(Limit, 1) ?? 200,
    };

    public static BlockPlaceParams Place(ParseResult args)
    {
        var p = new BlockPlaceParams
        {
            Grid = Selector(args.Words(), "block place needs a grid, e.g. block place name:\"Blue Ship\" --type <block type> --cell 0,1,0."),
            Type = args.GetValue(Type) ?? throw new FormatException("block place needs --type <block type>; block types lists them."),
            Cell = args.CellValue(Cell) ?? throw new FormatException("block place needs --cell x,y,z."),
            Forward = args.GetValue(Forward),
            Up = args.GetValue(Up),
            SkipChecks = args.GetValue(SkipChecks),
        };
        return Valid(p, p.Validate());
    }

    public static BlockDamageParams Damage(ParseResult args)
    {
        BlockRef r = BlockArgs.Get(args);
        double? amount = args.GetValue(Amount), fraction = args.GetValue(Fraction);
        if ((amount != null) == (fraction != null))
            throw new FormatException("block damage needs either --amount <health> or --fraction <0..1>.");
        var p = new BlockDamageParams { Block = r.Block, Grid = r.Grid, Cell = r.Cell, Name = r.Name, Amount = amount, Fraction = fraction };
        return Valid(p, p.ValidateDamage());
    }

    public static BlockRepairParams Repair(ParseResult args)
    {
        BlockRef r = BlockArgs.Get(args);
        var p = new BlockRepairParams { Block = r.Block, Grid = r.Grid, Cell = r.Cell, Name = r.Name, Ratio = args.GetValue(Ratio) };
        return Valid(p, p.ValidateRepair());
    }

    public static GridVelocityParams Velocity(ParseResult args)
    {
        var p = new GridVelocityParams
        {
            Grid = Selector(args.Words(), "velocity needs a grid, e.g. velocity name:\"Blue Ship\"."),
            Linear = args.GetValue(Linear),
            Angular = args.GetValue(Angular),
        };
        return Valid(p, p.Validate());
    }

    public static GridStaticParams Static(ParseResult args)
    {
        var words = args.Words();
        bool? on = null;
        if (words.Count > 1 && words[^1].ToLowerInvariant() is "on" or "off")
        {
            on = words[^1].Equals("on", StringComparison.OrdinalIgnoreCase);
            words.RemoveAt(words.Count - 1);
        }
        return new GridStaticParams { Grid = Selector(words, "static needs a grid, e.g. static name:\"Blue Ship\"."), Static = on };
    }

    private static T Valid<T>(T parameters, string? problem) => problem == null ? parameters : throw new FormatException(problem);
}
