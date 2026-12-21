using System.CommandLine;
using SE2.TestFramework.Protocol;
using static SE2.TestFramework.Cli.CommandLine;

namespace SE2.TestFramework.Cli;

/// <summary>Turns the character and respawn commands' arguments into requests. Problems are FormatExceptions (usage errors).</summary>
internal static class CharacterArgs
{
    public const string WhoHelp = "The character's selector (default: the local player's)";

    public static readonly Option<double?> Health = Number("--health", "n", "Above 0; character kill kills");
    public static readonly Option<double?> Energy = Number("--energy", "n", "Suit energy");
    public static readonly Option<double?> Oxygen = Number("--oxygen", "n", "Suit oxygen");
    public static readonly Option<double?> Hydrogen = Number("--hydrogen", "n", "Jetpack fuel");

    public static readonly Option<Vec3?> At = Vector("--at", "Where to put the new character (default: the game's choice)");
    public static readonly Option<bool> Force = Flag("--force", "Kill a living character first");

    /// <summary>Null: the local player's.</summary>
    public static string? Who(ParseResult args) => Who(args.Words());

    private static string? Who(List<string> words) => words.Count == 0 ? null : Selector(words, "Give a character.");

    public static CharacterSetParams Set(ParseResult args)
    {
        var p = new CharacterSetParams
        {
            Character = Who(args),
            Health = args.GetValue(Health),
            Energy = args.GetValue(Energy),
            Oxygen = args.GetValue(Oxygen),
            Hydrogen = args.GetValue(Hydrogen),
        };
        return p.Validate() is { } problem ? throw new FormatException(problem) : p;
    }

    public static CharacterJetpackParams Jetpack(ParseResult args)
    {
        var words = args.Words();
        bool? on = null;
        if (words.Count > 0 && words[^1].ToLowerInvariant() is "on" or "off")
        {
            on = words[^1].Equals("on", StringComparison.OrdinalIgnoreCase);
            words.RemoveAt(words.Count - 1);
        }
        return new CharacterJetpackParams { Character = Who(words), On = on };
    }

    public static PlayerRespawnParams Respawn(ParseResult args)
    {
        var p = new PlayerRespawnParams { Position = args.GetValue(At), Force = args.GetValue(Force) };
        return p.Validate() is { } problem ? throw new FormatException(problem) : p;
    }
}
