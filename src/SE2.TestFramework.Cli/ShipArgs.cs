using System.CommandLine;
using SE2.TestFramework.Protocol;
using static SE2.TestFramework.Cli.CommandLine;

namespace SE2.TestFramework.Cli;

/// <summary>Turns the ship and seat commands' arguments into requests. Problems are FormatExceptions (usage errors).</summary>
internal static class ShipArgs
{
    public static readonly Option<double?> Forward = Number("--forward", "0..1", "Thrust forward");
    public static readonly Option<double?> Backward = Number("--backward", "0..1", "Thrust backward");
    public static readonly Option<double?> Left = Number("--left", "0..1", "Thrust left");
    public static readonly Option<double?> Right = Number("--right", "0..1", "Thrust right");
    public static readonly Option<double?> Up = Number("--up", "0..1", "Thrust up");
    public static readonly Option<double?> Down = Number("--down", "0..1", "Thrust down");

    public static readonly Option<double?> Pitch = Number("--pitch", "rad/s", "Turn the nose up (negative: down)");
    public static readonly Option<double?> Yaw = Number("--yaw", "rad/s", "Turn the nose right (negative: left)");
    public static readonly Option<double?> Roll = Number("--roll", "rad/s", "Roll right (negative: left)");

    public static readonly Option<double?> Ticks = Number("--ticks", "n",
        $"Server ticks to hold it, 60 a second (default {ShipControlParams.DefaultTicks}, at most {ShipControlParams.MaxTicks})");

    public static ShipControlParams Move(ParseResult args)
    {
        Vec3? move = Thrust(args);
        TurnRate? rotate = Turn(args);
        if (move == null && rotate == null)
            throw new FormatException("ship move needs a direction, e.g. --forward 1 or --yaw 0.5.");
        return Control(args, move, rotate);
    }

    public static ShipControlParams Rotate(ParseResult args) =>
        Control(args, null, Turn(args) ?? throw new FormatException("ship rotate needs --pitch, --yaw or --roll."));

    private static ShipControlParams Control(ParseResult args, Vec3? move, TurnRate? rotate)
    {
        var p = new ShipControlParams { Grid = Grid(args), Move = move, Rotate = rotate, Ticks = args.Whole(Ticks, 1) ?? ShipControlParams.DefaultTicks };
        return p.Validate() is { } problem ? throw new FormatException(problem) : p;
    }

    public static string Grid(ParseResult args) => Grid(args.Words());

    private static string Grid(IEnumerable<string> words) => Selector(words, "ship needs a grid, e.g. ship name:\"Blue Ship\".");

    public static ShipDampenersParams Dampeners(ParseResult args)
    {
        var words = args.Words();
        bool? on = null;
        if (words.Count > 1 && words[^1].ToLowerInvariant() is "on" or "off")
        {
            on = words[^1].Equals("on", StringComparison.OrdinalIgnoreCase);
            words.RemoveAt(words.Count - 1);
        }
        return new ShipDampenersParams { Grid = Grid(words), On = on };
    }

    /// <summary>Null when no direction is given.</summary>
    private static Vec3? Thrust(ParseResult args)
    {
        double? forward = Strength(args, Forward), backward = Strength(args, Backward);
        double? left = Strength(args, Left), right = Strength(args, Right);
        double? up = Strength(args, Up), down = Strength(args, Down);
        if ((forward != null && backward != null) || (left != null && right != null) || (up != null && down != null))
            throw new FormatException("Give only one of two opposite directions.");
        return (forward ?? backward ?? left ?? right ?? up ?? down) == null ? null : ShipAxes.Move(new SixDirections
        {
            Forward = forward ?? 0,
            Backward = backward ?? 0,
            Left = left ?? 0,
            Right = right ?? 0,
            Up = up ?? 0,
            Down = down ?? 0,
        });
    }

    private static double? Strength(ParseResult args, Option<double?> option) => args.GetValue(option) switch
    {
        null => null,
        >= 0 and <= 1 and var n => n,
        _ => throw new FormatException($"{option.Name} must be a number from 0 to 1."),
    };

    /// <summary>Null when no turn is given.</summary>
    private static TurnRate? Turn(ParseResult args)
    {
        double? pitch = args.GetValue(Pitch), yaw = args.GetValue(Yaw), roll = args.GetValue(Roll);
        return (pitch ?? yaw ?? roll) == null ? null : new TurnRate(pitch ?? 0, yaw ?? 0, roll ?? 0);
    }
}
