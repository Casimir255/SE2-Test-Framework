namespace SE2.TestFramework.Agent;

/// <summary>Which world the game was started into (plain .NET, no game types; linked into the tests).</summary>
public static class BootWorld
{
    private const string Save = "-start:", Content = "-startContent:";

    /// <summary>
    /// The container id a "se2test launch --scenario/--world" run boots into, or null when it wasn't started that way
    /// (those always have -noAutosave). The same order as the game's: a save wins over a scenario.
    /// </summary>
    public static string? ContainerId(string[] argv)
    {
        if (!argv.Contains("-noAutosave", StringComparer.OrdinalIgnoreCase) || argv.Contains("-startLast", StringComparer.OrdinalIgnoreCase))
            return null;
        return Value(argv, Save) ?? (Value(argv, Content) is { } name ? "$Content:" + name : null);
    }

    /// <summary>Whether the first world that came up is the one the game was started into. Unknown counts as no.</summary>
    public static bool Is(string[] argv, string? loadedContainerId) =>
        ContainerId(argv) is { } expected && expected.Equals(loadedContainerId, StringComparison.OrdinalIgnoreCase);

    private static string? Value(string[] argv, string option) =>
        argv.FirstOrDefault(a => a.StartsWith(option, StringComparison.OrdinalIgnoreCase) && a.Length > option.Length)?[option.Length..];
}
