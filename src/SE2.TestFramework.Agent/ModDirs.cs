namespace SE2.TestFramework.Agent;

/// <summary>Folders the game was told to look for local mods in (plain .NET, no game types; linked into the tests).</summary>
public static class ModDirs
{
    private const string Argument = "-globalProjectDirs:";

    /// <summary>
    /// What "se2test launch --mod" started the game with. Read as GameApp.TryGetGlobalProjectDirs does: the first such
    /// argument, split at ';', without quotes.
    /// </summary>
    public static List<string> FromCommandLine(string[] argv) =>
        (argv.FirstOrDefault(a => a.StartsWith(Argument, StringComparison.Ordinal))?[Argument.Length..] ?? "")
            .Split(';').Select(d => d.Replace("\"", "").Trim())
            // The game resolves a relative one against each project's folder. The framework never passes one.
            .Where(Path.IsPathFullyQualified)
            .Select(d => Path.TrimEndingDirectorySeparator(Path.GetFullPath(d)))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}
