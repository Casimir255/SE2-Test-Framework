using System.CommandLine;
using SE2.TestFramework.Protocol;
using static SE2.TestFramework.Cli.CommandLine;

namespace SE2.TestFramework.Cli;

/// <summary>Turns the env commands' arguments into requests. Problems are FormatExceptions (usage errors).</summary>
internal static class EnvironmentArgs
{
    public const string WhereHelp = "At this entity (default: the local player)";

    public static readonly Option<Vec3?> At = Vector("--at", "At this point (world metres) instead of an entity");

    public static readonly Option<Vec3?> Point = Vector("--point", "The ray's target: a point");
    public static readonly Option<string> To = Text("--to", "selector", "The ray's target: the middle of an entity");
    public static readonly Option<Vec3?> Direction = Vector("--dir", "The ray's direction, world axes");
    public static readonly Option<double?> Length = Number("--length", "metres", "How far, at most 10000 (default: to the target, or 1000 with --dir)");
    public static readonly Option<string[]> Ignore = Texts("--ignore", "selector", "Go through this entity; may be repeated");

    public static EnvPlaceParams Place(ParseResult args)
    {
        var p = new EnvPlaceParams { Point = args.GetValue(At), Entity = Entity(args) };
        return p.Validate() is { } problem ? throw new FormatException(problem) : p;
    }

    public static EnvRaycastParams Ray(ParseResult args)
    {
        var p = new EnvRaycastParams
        {
            FromPoint = args.GetValue(At),
            FromEntity = Entity(args),
            ToPoint = args.GetValue(Point),
            ToEntity = args.GetValue(To) is { } to ? EntitySelector.Parse(to).ToString() : null,
            Direction = args.GetValue(Direction),
            Length = args.GetValue(Length),
            Ignore = args.GetValue(Ignore) is { Length: > 0 } ignore ? ignore.Select(s => EntitySelector.Parse(s).ToString()).ToList() : null,
        };
        if (p.ToPoint == null && p.ToEntity == null && p.Direction == null)
            throw new FormatException("env ray needs --point x,y,z, --to <selector> or --dir x,y,z.");
        return p.Validate() is { } problem ? throw new FormatException(problem) : p;
    }

    /// <summary>Null: the local player.</summary>
    public static string? Entity(ParseResult args) => args.Words() is { Count: > 0 } words ? Selector(words, "Give an entity.") : null;
}
