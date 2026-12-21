namespace SE2.TestFramework.Protocol;

// ---- mods.check ----

public static class ModDefinitionKinds
{
    public const string Block = "block";
    public const string Item = "item";
    public const string Prefab = "prefab";
    public const string Other = "other";
}

public sealed record ExpectedDefinition
{
    /// <summary>The definition's GUID.</summary>
    public string Id { get; init; } = "";
    /// <summary>One of <see cref="ModDefinitionKinds"/>. Null or "other": any type is fine.</summary>
    public string? Kind { get; init; }
    /// <summary>For a file that changes another definition (an override .partialdef): the file's own GUID. <see cref="Id"/> is the definition it changes.</summary>
    public string? Override { get; init; }
}

public sealed record ModsCheckParams
{
    public List<ExpectedDefinition> Definitions { get; init; } = new();
    /// <summary>The mod's project id. With it, the answer says whether the game has each definition from this mod.</summary>
    public string? Project { get; init; }
    /// <summary>What else names the mod in the log: its project id, name, folder and files. The GUIDs above always count.</summary>
    public List<string> Mentions { get; init; } = new();

    /// <summary>Null when valid, else the problem.</summary>
    public string? Validate() =>
        Definitions == null || Mentions == null ? "definitions and mentions must be lists."
        : Definitions.FirstOrDefault(d => !Guid.TryParse(d.Id, out _)) is { } bad ? $"'{bad.Id}' is not a definition's GUID."
        : Definitions.FirstOrDefault(d => d.Override != null && !Guid.TryParse(d.Override, out _)) is { } change ? $"'{change.Override}' is not a GUID."
        : Project != null && !Guid.TryParse(Project, out _) ? $"'{Project}' is not a project id."
        : Definitions.FirstOrDefault(d => d.Kind is not (null or ModDefinitionKinds.Block or ModDefinitionKinds.Item or ModDefinitionKinds.Prefab or ModDefinitionKinds.Other)) is { } unknown
            ? $"'{unknown.Kind}' is not a kind of definition: block, item, prefab or other."
        : null;
}

public sealed record CheckedDefinition
{
    public string Id { get; init; } = "";
    public bool Loaded { get; init; }
    /// <summary>Full name of its type in the game. Null when it is not loaded.</summary>
    public string? Type { get; init; }
    /// <summary>Its stable name (the file name).</summary>
    public string? Name { get; init; }
    /// <summary>What it is in the game, one of <see cref="ModDefinitionKinds"/>.</summary>
    public string? Kind { get; init; }
    /// <summary>
    /// Whether the game has it from the mod asked for, or for an override, applied the mod's change to it. False: it is
    /// from another project, or not changed. Null: can't tell.
    /// </summary>
    public bool? FromMod { get; init; }
    /// <summary>For a block: whether it can be placed. Null for the others.</summary>
    public bool? Placeable { get; init; }
    /// <summary>Why it is not placeable, or not what was expected.</summary>
    public string? Note { get; init; }
}

public sealed record ModsCheckResult
{
    /// <summary>One for each definition asked for, in that order.</summary>
    public List<CheckedDefinition> Definitions { get; init; } = new();
    /// <summary>What the game logged since it started that names the mod or one of the definitions.</summary>
    public List<ErrorEntry> Errors { get; init; } = new();
    /// <summary>Set when errors may be missing here.</summary>
    public string? Warning { get; init; }
}

/// <summary>Finds names in log lines.</summary>
public static class ModMentions
{
    /// <summary>
    /// Whether the message has the name in it, in any case, with either kind of slash, and not as a part of a longer word.
    /// </summary>
    public static bool Has(string message, string name)
    {
        name = Slashes(name.Trim());
        if (name.Length < 3)
            return false;
        message = Slashes(message);
        for (int at = 0; (at = message.IndexOf(name, at, StringComparison.OrdinalIgnoreCase)) >= 0; at++)
            if (!IsWord(message, at - 1) && !IsWord(message, at + name.Length))
                return true;
        return false;
    }

    /// <summary>The errors that name the mod or one of its definitions. Another mod can have the same names: ModCheck tells them apart.</summary>
    public static List<ErrorEntry> Of(IEnumerable<ErrorEntry> errors, ModsCheckParams mod)
    {
        var names = mod.Mentions.Concat(mod.Definitions.SelectMany(d => new[] { d.Id, d.Override ?? "" })).ToList();
        return errors.Where(e => names.Any(n => Has(e.Message, n))).ToList();
    }

    private static string Slashes(string text) => text.Replace(@"\\", "/").Replace('\\', '/');

    private static bool IsWord(string text, int at) => at >= 0 && at < text.Length && (char.IsLetterOrDigit(text[at]) || text[at] == '_');
}

// ---- grids.create ----

public sealed record GridCreateParams
{
    /// <summary>The block it is made of: stable name, display name or GUID (see blocks.types).</summary>
    public string Block { get; init; } = "";
    /// <summary>World metres.</summary>
    public Vec3 Position { get; init; } = Vec3.Zero;
    /// <summary>Name for the grid (handy for name: selectors).</summary>
    public string? Name { get; init; }
    /// <summary>A station, so it stays where it is.</summary>
    public bool Static { get; init; }

    /// <summary>Null when valid, else the problem.</summary>
    public string? Validate() =>
        string.IsNullOrWhiteSpace(Block) ? "block is required (see blocks.types)."
        : Position == null || !EnvironmentMath.IsFinite(Position) ? "The position must be three numbers."
        : null;
}
