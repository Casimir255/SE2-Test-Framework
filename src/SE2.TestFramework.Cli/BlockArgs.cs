using System.CommandLine;
using SE2.TestFramework.Protocol;
using static SE2.TestFramework.Cli.CommandLine;

namespace SE2.TestFramework.Cli;

/// <summary>Turns the block and power commands' arguments into requests. Problems are FormatExceptions (usage errors).</summary>
internal static class BlockArgs
{
    public const string TargetHelp = "The block's entity id, or its grid's selector with --cell or --name";

    public static readonly Option<string> Type = Text("--type", "substr", "Part of the block type");
    public static readonly Option<string> NameContains = Text("--name", "substr", "Part of the block name");
    public static readonly Option<double?> Limit = Number("--limit", "n", "Most blocks to list (default 200)");

    public static readonly Option<int[]?> Cell = CommandLine.Cell("--cell", "The block at this cell of the grid");
    public static readonly Option<string> Name = Text("--name", "block name", "The block with this name on the grid");

    public static readonly Option<bool> On = Flag("--on", "Switch it on");
    public static readonly Option<bool> Off = Flag("--off", "Switch it off");
    public static readonly Option<string> Rename = Text("--rename", "name", "New block name");
    public static readonly Option<string[]> Setting = Texts("--set", "Component.Property=value", "Change a setting (repeatable)");

    public static BlocksListParams List(ParseResult args) => new()
    {
        Grid = Selector(args.Words(), "blocks needs a grid, e.g. blocks name:\"Blue Ship\"."),
        TypeContains = args.GetValue(Type),
        NameContains = args.GetValue(NameContains),
        Limit = args.GetValue(Limit) is { } n
            ? n is >= 1 and <= int.MaxValue ? (int)n : throw new FormatException("--limit must be at least 1.")
            : 200,
    };

    public static BlockRef Get(ParseResult args)
    {
        BlockRef r = Ref(args);
        return r.Validate() is { } problem ? throw new FormatException(problem) : r;
    }

    public static BlockSetParams Set(ParseResult args)
    {
        if (args.GetValue(On) && args.GetValue(Off))
            throw new FormatException("Give either --on or --off.");
        BlockRef r = Ref(args);
        var settings = new Dictionary<string, object?>();
        foreach (string pair in args.GetValue(Setting) ?? [])
        {
            int eq = pair.IndexOf('=');
            if (eq <= 0)
                throw new FormatException($"--set needs Component.Property=value but got '{pair}'.");
            // Always text: the agent converts it to the setting's type.
            if (!settings.TryAdd(pair[..eq].Trim(), pair[(eq + 1)..]))
                throw new FormatException($"--set {pair[..eq].Trim()} is given twice.");
        }
        var set = new BlockSetParams
        {
            Block = r.Block,
            Grid = r.Grid,
            Cell = r.Cell,
            Name = r.Name,
            Enabled = args.GetValue(On) ? true : args.GetValue(Off) ? false : null,
            CustomName = args.GetValue(Rename),
            Settings = settings.Count > 0 ? settings : null,
        };
        if (set.Enabled == null && set.CustomName == null && set.Settings == null)
            throw new FormatException("block set needs --on, --off, --rename <name> or --set Component.Property=value.");
        return set.ValidateChange() is { } problem ? throw new FormatException(problem) : set;
    }

    public static GridPowerParams Power(ParseResult args)
    {
        var words = args.Words();
        bool? on = null;
        if (words.Count > 1 && words[^1].ToLowerInvariant() is "on" or "off")
        {
            on = words[^1].Equals("on", StringComparison.OrdinalIgnoreCase);
            words.RemoveAt(words.Count - 1);
        }
        return new GridPowerParams { Grid = Selector(words, "power needs a grid, e.g. power name:\"Blue Ship\"."), On = on };
    }

    /// <summary>With --cell or --name the selector is the grid, without them it is the block itself.</summary>
    private static BlockRef Ref(ParseResult args)
    {
        string selector = Selector(args.Words(), "block needs a block's entity id, or a grid with --cell x,y,z or --name <block name>.");
        int[]? cell = args.CellValue(Cell);
        string? name = args.GetValue(Name);
        if (cell != null || name != null)
            return new BlockRef { Grid = selector, Cell = cell, Name = name };
        return EntitySelector.Parse(selector).Kind == SelectorKind.Id
            ? new BlockRef { Block = selector }
            : throw new FormatException($"{selector} is not a block's entity id. If it is a grid, add --cell x,y,z or --name <block name>.");
    }
}
