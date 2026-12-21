using System.CommandLine;
using System.Globalization;
using SE2.TestFramework.Protocol;
using static SE2.TestFramework.Cli.CommandLine;

namespace SE2.TestFramework.Cli;

/// <summary>Turns the entity, wait and spawn commands' arguments into requests. Problems are FormatExceptions (usage errors).</summary>
internal static class EntityArgs
{
    public static readonly Option<string> Type = Text("--type", "substr", "Part of the type label (CubeGrid, Character, Voxel, Encounter...) or component:<Name>");
    public static readonly Option<string> Select = Text("--select", "selector", "Only the entities this selector matches");
    public static readonly Option<Vec3?> Near = Vector("--near", "Only entities within --radius of this point");
    public static readonly Option<double?> Radius = Number("--radius", "metres", "Distance from the point");
    public static readonly Option<double?> Limit = Number("--limit", "n", "Most entities to list (default 200)");
    public static readonly Option<bool> Components = Flag("--components", "Include component names");
    public static readonly Option<bool> Children = Flag("--children", "Include blocks");

    public static readonly Option<string> To = Text("--to", "selector", "Teleport to this entity");
    public static readonly Option<Vec3?> Offset = Vector("--offset", "Added to the destination");

    public static readonly Option<Vec3?> Point = Vector("--point", "near: the point");
    public static readonly Option<double?> Max = Number("--max", "m/s", "slow: highest speed");
    public static readonly Option<double?> Min = Number("--min", "m/s", "fast: lowest speed");
    public static readonly Option<double?> For = Number("--for", "seconds", "How long to wait (default 10)");

    public static readonly Option<string> Blueprint = Text("--blueprint", "name", "Blueprint to paste (see se2test blueprints)");
    public static readonly Option<Vec3?> At = Vector("--at", "Where to put it (required)");
    public static readonly Option<string> OneBlock = Text("--block", "type", "Instead of a blueprint: this one block (see se2test block types)");
    public static readonly Option<bool> Station = Flag("--static", "With --block: a station, which stays in place");
    public static readonly Option<string> GridName = Text("--name", "grid name", "Name for the new grid");

    public static readonly Option<string> NewBlueprint = Text("--name", "name", "Name for the new blueprint (required)");

    public static EntitiesQueryParams Query(ParseResult args)
    {
        var near = args.GetValue(Near);
        var radius = args.GetValue(Radius);
        if ((near == null) != (radius == null))
            throw new FormatException("--near and --radius go together.");
        return new EntitiesQueryParams
        {
            TypeContains = args.GetValue(Type),
            Selector = args.GetValue(Select),
            Near = near,
            Radius = radius,
            Limit = (int)(args.GetValue(Limit) ?? 200),
            IncludeComponents = args.GetValue(Components),
            IncludeChildren = args.GetValue(Children),
        };
    }

    /// <summary>Either To (with Offset) or Position, which already has the offset in it.</summary>
    public static TeleportParams Teleport(ParseResult args)
    {
        var words = args.Words();
        var offset = args.GetValue(Offset);
        if (args.GetValue(To) is { } to)
            return words.Count == 0
                ? new TeleportParams { To = EntitySelector.Parse(to).ToString(), Offset = offset }
                : throw new FormatException("teleport takes either x y z or --to <selector>.");
        if (words.Count != 3)
            throw new FormatException("teleport needs x y z, or --to <selector>.");
        var p = words.Select(w => double.Parse(w, CultureInfo.InvariantCulture)).ToArray();
        offset ??= Vec3.Zero;
        return new TeleportParams { Position = new Vec3(p[0] + offset.X, p[1] + offset.Y, p[2] + offset.Z) };
    }

    public static string Entity(ParseResult args, string command) => Entity(args.Words(), command);

    private static string Entity(IEnumerable<string> words, string command) =>
        Selector(words, $"{command} needs an entity selector (id:45:1, name:\"Blue Ship\", player:local).");

    public static WaitParams Wait(ParseResult args)
    {
        var words = args.Words();
        if (words.Count < 2)
            throw new FormatException("wait needs a condition and a selector, e.g. wait exists name:\"Blue Ship\".");
        var condition = new WaitCondition
        {
            Kind = words[0].ToLowerInvariant(),
            Entity = Entity(words.Skip(1), "wait"),
            Point = args.GetValue(Point),
            Radius = args.GetValue(Radius),
            MaxSpeed = args.GetValue(Max),
            MinSpeed = args.GetValue(Min),
        };
        return condition.Validate() is { } problem
            ? throw new FormatException(problem)
            : new WaitParams { Condition = condition, TimeoutMs = (int)((args.GetValue(For) ?? 10) * 1000) };
    }

    public static (string Selector, string Name) CreateBlueprint(ParseResult args)
    {
        string name = args.GetValue(NewBlueprint) ?? throw new FormatException("blueprints create needs --name <blueprint name>.");
        return (Entity(args, "blueprints create"), name);
    }

    /// <summary>Null: spawn a blueprint.</summary>
    public static GridCreateParams? NewGrid(ParseResult args)
    {
        if (args.GetValue(OneBlock) is not { } block)
            return args.GetValue(Station) ? throw new FormatException("--static goes with --block. For a blueprint, use se2test static.") : null;
        if (args.GetValue(Blueprint) != null || args.Words().Count > 0)
            throw new FormatException("spawn takes a blueprint or --block, not both.");
        var create = new GridCreateParams
        {
            Block = block,
            Position = args.GetValue(At) ?? throw new FormatException("spawn needs --at x,y,z."),
            Name = args.GetValue(GridName),
            Static = args.GetValue(Station),
        };
        return create.Validate() is { } problem ? throw new FormatException(problem) : create;
    }

    public static SpawnParams Spawn(ParseResult args)
    {
        var words = args.Words();
        return new SpawnParams
        {
            Blueprint = args.GetValue(Blueprint) ?? (words.Count > 0 ? string.Join(' ', words)
                : throw new FormatException("spawn needs --blueprint <name> (see se2test blueprints).")),
            Position = args.GetValue(At) ?? throw new FormatException("spawn needs --at x,y,z."),
            Name = args.GetValue(GridName),
        };
    }
}
