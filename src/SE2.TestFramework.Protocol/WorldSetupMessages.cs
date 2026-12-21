namespace SE2.TestFramework.Protocol;

// ---- world.mode ----

public static class WorldModes
{
    public const string Creative = "creative";
    public const string Survival = "survival";

    /// <summary>Null when it is a mode (any case), else the problem.</summary>
    public static string? Validate(string mode) =>
        IsCreative(mode) || mode.Equals(Survival, StringComparison.OrdinalIgnoreCase) ? null
            : $"Unknown mode '{mode}'. Use {Creative} or {Survival}.";

    public static bool IsCreative(string mode) => mode.Equals(Creative, StringComparison.OrdinalIgnoreCase);
}

public sealed record WorldModeParams
{
    /// <summary>creative or survival, for the whole world. Null only reads.</summary>
    public string? Mode { get; init; }
    /// <summary>Also change a world the agent did not load. The mode is saved with the world.</summary>
    public bool Force { get; init; }

    public string? Validate() => Mode == null ? null : WorldModes.Validate(Mode);
}

public sealed record WorldModeResult
{
    /// <summary>The whole world's mode: creative or survival.</summary>
    public string Mode { get; init; } = "";
    /// <summary>Players who are in creative by themselves, whatever the world's mode is. Setting survival clears them.</summary>
    public int CreativePlayers { get; init; }
    public string? Note { get; init; }
}

// ---- mods.list ----

public static class ContentSources
{
    public const string Local = "local";
    public const string Workshop = "workshop";
}

public sealed record ModInfo
{
    /// <summary>The mod's project id (a GUID).</summary>
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string? Version { get; init; }
    /// <summary>local or workshop.</summary>
    public string Source { get; init; } = ContentSources.Local;
    /// <summary>The Steam Workshop item, for workshop mods.</summary>
    public string? WorkshopId { get; init; }
    /// <summary>The project folder, for local mods.</summary>
    public string? Path { get; init; }
    /// <summary>Why the mod can't be loaded now (only in <see cref="ModsListResult.Unavailable"/>).</summary>
    public string? Problem { get; init; }
}

public sealed record ModsListResult
{
    /// <summary>Content mods on this computer that a world can be loaded with.</summary>
    public List<ModInfo> Available { get; init; } = new();
    /// <summary>Known mods that can't be loaded now, e.g. subscribed but not downloaded.</summary>
    public List<ModInfo>? Unavailable { get; init; }
    /// <summary>Mods of the loaded world. Null when no world is loaded.</summary>
    public List<ModInfo>? Active { get; init; }
    public string? Note { get; init; }
}

/// <summary>The checks world.load and world.create share.</summary>
internal static class WorldSetupChecks
{
    public static string? Validate(string? mode, List<string>? mods) =>
        mode != null && WorldModes.Validate(mode) is { } problem ? problem
            : mods != null && mods.Any(string.IsNullOrWhiteSpace) ? "A mod's id or name is empty."
            : null;
}
