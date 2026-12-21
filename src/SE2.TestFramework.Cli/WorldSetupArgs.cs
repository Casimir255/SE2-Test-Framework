using System.CommandLine;
using SE2.TestFramework.Protocol;
using static SE2.TestFramework.Cli.CommandLine;

namespace SE2.TestFramework.Cli;

/// <summary>Turns the mode and mod arguments into requests. Problems are FormatExceptions (usage errors).</summary>
internal static class WorldSetupArgs
{
    public static readonly Option<bool> Force = CommandLine.Flag("--force", "Also change the player's own world; its next save keeps the mode");
    public static readonly Option<string> Mode = Text("--mode", "creative|survival", "Mode of the whole world, set once it is loaded");
    public static readonly Option<string[]> Mod = Texts("--mod", "id or name",
        "Load with this mod from se2test mods, instead of the world's own mods (repeatable)");

    /// <summary>Null: only show it.</summary>
    public static string? NewMode(ParseResult args) => args.Words() switch
    {
        [] => null,
        [var mode] => Checked(mode),
        var words => throw new FormatException($"world mode takes creative or survival but got '{string.Join(' ', words)}'."),
    };

    public static WorldLoadParams Load(ParseResult args)
    {
        var p = new WorldLoadParams { Save = SessionArgs.WorldKey(args, "load", "save"), Mode = ModeOption(args), Mods = Mods(args) };
        return p.Validate() is { } problem ? throw new FormatException(problem) : p;
    }

    public static WorldCreateParams Create(ParseResult args)
    {
        var p = new WorldCreateParams
        {
            Scenario = SessionArgs.WorldKey(args, "create", "scenario"),
            Name = args.GetValue(SessionArgs.WorldName),
            Mode = ModeOption(args),
            Mods = Mods(args),
        };
        return p.Validate() is { } problem ? throw new FormatException(problem) : p;
    }

    private static string? ModeOption(ParseResult args) => args.GetValue(Mode) is { } mode ? Checked(mode) : null;

    private static List<string>? Mods(ParseResult args) => args.GetValue(Mod) is { Length: > 0 } mods ? [.. mods] : null;

    private static string Checked(string mode) =>
        WorldModes.Validate(mode) is { } problem ? throw new FormatException(problem) : mode.ToLowerInvariant();
}
