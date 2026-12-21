namespace SE2.TestFramework.Mods;

public sealed class ModLintOptions
{
    /// <summary>The SpaceEngineers2 folder. Null finds the Steam install.</summary>
    public string? GameFolder { get; init; }

    /// <summary>False checks only what needs no game: the project file, JSON, layout and GUIDs inside the mod.</summary>
    public bool UseGame { get; init; } = true;
}

public sealed record ModLintResult(ModFolder Mod, string? GameVersion, IReadOnlyList<ModProblem> Problems)
{
    public IEnumerable<ModProblem> Errors => Problems.Where(p => p.Severity == ModSeverity.Error);

    public IEnumerable<ModProblem> Warnings => Problems.Where(p => p.Severity == ModSeverity.Warning);

    /// <summary>One problem per line.</summary>
    public override string ToString() => string.Join(Environment.NewLine, Problems);
}

/// <summary>Finds broken files in a content mod without starting the game.</summary>
public static class ModLint
{
    /// <summary>
    /// Checks a mod folder (the one with the .vrgproj file). If the game isn't installed, types and references are not
    /// checked, and a warning says so.
    /// </summary>
    public static ModLintResult Check(string folder, ModLintOptions? options = null)
    {
        options ??= new();
        string? installed = options.UseGame ? options.GameFolder ?? GameFolder.Find() : null;
        return Check(folder, installed == null ? null : GameContent.Load(installed), options.UseGame);
    }

    internal static ModLintResult Check(string folder, GameContent? game, bool wantsGame)
    {
        ModFolder mod = ModFolder.Load(folder, game);
        var run = new LintRun(mod, game);
        run.Check();
        if (game == null && wantsGame)
            run.Report(ModSeverity.Warning, ModCodes.NoGame, ".", null, "Space Engineers 2 was not found, so types and references are not checked.");
        var problems = mod.Problems.Concat(run.Problems).Distinct()
            .OrderBy(p => p.File, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Line ?? 0).ThenBy(p => p.Code, StringComparer.Ordinal).ToList();
        return new ModLintResult(mod, game?.Version, problems);
    }
}
