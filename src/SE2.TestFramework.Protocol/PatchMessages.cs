namespace SE2.TestFramework.Protocol;

// ---- plugins.patches ----

public sealed record PatchesParams
{
    /// <summary>Only methods patched by a plugin with this text in its name.</summary>
    public string? Plugin { get; init; }
    /// <summary>Only methods that two or more plugins patch.</summary>
    public bool ConflictsOnly { get; init; }
}

public sealed record PatchesResult
{
    /// <summary>The patched methods: conflicts first, the worst on top, then by name.</summary>
    public List<PatchedMethod> Methods { get; init; } = new();
    /// <summary>How many of <see cref="Methods"/> have a conflict.</summary>
    public int Conflicts { get; init; }
    /// <summary>What could not be worked out. A conflict may hide in there.</summary>
    public List<PatchUnknown> Unknown { get; init; } = new();
    public string? Note { get; init; }
}

public sealed record PatchedMethod
{
    /// <summary>Full.Type.Method(Full.Parameter.Types). Without the brackets when the files don't say which overload.</summary>
    public string Target { get; init; } = "";
    /// <summary>The assembly the method is in, when known.</summary>
    public string? Assembly { get; init; }
    public List<PatchEntry> Patches { get; init; } = new();
    public PatchConflict? Conflict { get; init; }
}

public static class PatchKinds
{
    public const string Prefix = "prefix";
    public const string Postfix = "postfix";
    public const string Transpiler = "transpiler";
    public const string Finalizer = "finalizer";
    // Harmony 2.4 and later: around a call inside the target.
    public const string InnerPrefix = "inner prefix";
    public const string InnerPostfix = "inner postfix";
}

public sealed record PatchEntry
{
    /// <summary>Harmony's priority for patches that don't set one.</summary>
    public const int NormalPriority = 400;

    /// <summary>See <see cref="PatchKinds"/>.</summary>
    public string Kind { get; init; } = "";
    /// <summary>The assembly the patch method is in. Empty when unknown.</summary>
    public string Plugin { get; init; } = "";
    /// <summary>Full.Type.Method of the patch.</summary>
    public string Method { get; init; } = "";
    /// <summary>The Harmony id it was made with, when known.</summary>
    public string? Owner { get; init; }
    public int Priority { get; init; } = NormalPriority;
    /// <summary>A prefix that returns bool: returning false skips the original and other prefixes.</summary>
    public bool CanSkip { get; init; }
    /// <summary>Made by this framework's agent. Never counted as a conflict.</summary>
    public bool Agent { get; init; }
    public string? Note { get; init; }
}

public static class PatchSeverities
{
    /// <summary>A prefix can skip the original and the other plugins' prefixes.</summary>
    public const string High = "high";
    /// <summary>A transpiler rewrites the code the others count on.</summary>
    public const string Medium = "medium";
    /// <summary>All patches run. Only worth knowing.</summary>
    public const string Note = "note";
}

public sealed record PatchConflict
{
    /// <summary>See <see cref="PatchSeverities"/>.</summary>
    public string Severity { get; init; } = PatchSeverities.Note;
    public List<string> Plugins { get; init; } = new();
    public string Reason { get; init; } = "";
}

public sealed record PatchUnknown
{
    /// <summary>The plugin it is about, when known.</summary>
    public string? Plugin { get; init; }
    /// <summary>The method, class or file it is about.</summary>
    public string Where { get; init; } = "";
    public string Reason { get; init; } = "";
}

/// <summary>When patches of one method are a conflict. The same for the running game and for files.</summary>
public static class PatchRules
{
    /// <summary>Null unless two or more plugins, not counting the agent, patch the method.</summary>
    public static PatchConflict? Check(IEnumerable<PatchEntry> patches)
    {
        var counted = patches.Where(p => !p.Agent && p.Plugin.Length > 0).ToList();
        List<string> plugins = Names(counted);
        if (plugins.Count < 2)
            return null;

        List<string> skipping = Names(counted.Where(p => p.Kind == PatchKinds.Prefix && p.CanSkip));
        List<string> rewriting = Names(counted.Where(p => p.Kind == PatchKinds.Transpiler));
        var (severity, reason) = skipping.Count > 0
            ? (PatchSeverities.High, $"A prefix of {string.Join(", ", skipping)} returns bool: it can skip the original and the other plugins' prefixes.")
            : rewriting.Count > 1
            ? (PatchSeverities.Medium, $"Transpilers of {string.Join(", ", rewriting)} rewrite the same code: each gets what the one before it left.")
            : rewriting.Count == 1
            ? (PatchSeverities.Medium, $"A transpiler of {rewriting[0]} rewrites the code the other plugins' patches were made for.")
            : (PatchSeverities.Note, "All of these patches run. The order depends on their priorities.");
        return new PatchConflict { Severity = severity, Plugins = plugins, Reason = reason };
    }

    /// <summary>Checks every method, then sorts and filters.</summary>
    public static PatchesResult Result(IEnumerable<PatchedMethod> methods, IEnumerable<PatchUnknown> unknown, PatchesParams filter, string? note = null)
    {
        bool Wanted(string? plugin) => filter.Plugin == null || (plugin ?? "").Contains(filter.Plugin, StringComparison.OrdinalIgnoreCase);

        var shown = methods.Select(m => m with { Conflict = Check(m.Patches) })
            .Where(m => m.Patches.Any(p => Wanted(p.Plugin)) && (!filter.ConflictsOnly || m.Conflict != null))
            .OrderBy(m => Rank(m.Conflict)).ThenBy(m => m.Target, StringComparer.Ordinal).ToList();
        return new PatchesResult
        {
            Methods = shown,
            Conflicts = shown.Count(m => m.Conflict != null),
            // Without a plugin's name it can be about any of them.
            Unknown = unknown.Where(u => string.IsNullOrEmpty(u.Plugin) || Wanted(u.Plugin)).Distinct().ToList(),
            Note = note,
        };
    }

    private static List<string> Names(IEnumerable<PatchEntry> patches) =>
        patches.Select(p => p.Plugin).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();

    private static int Rank(PatchConflict? c) => c?.Severity switch
    {
        PatchSeverities.High => 0,
        PatchSeverities.Medium => 1,
        PatchSeverities.Note => 2,
        _ => 3,
    };
}
