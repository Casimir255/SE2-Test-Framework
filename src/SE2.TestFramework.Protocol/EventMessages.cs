namespace SE2.TestFramework.Protocol;

// ---- events.* ----

public static class EventTypes
{
    /// <summary>A top-level entity or a grid appeared. Not sent for the single blocks of a grid.</summary>
    public const string EntityAdded = "entity.added";
    public const string EntityRemoved = "entity.removed";
    /// <summary>A block took damage. When the hit destroys the block, its block.destroyed comes first.</summary>
    public const string BlockDamaged = "block.damaged";
    /// <summary>A block broke, once per block. Removing or grinding down a block does not count. An explosion
    /// can destroy blocks outright, without a block.damaged.</summary>
    public const string BlockDestroyed = "block.destroyed";
    public const string PlayerSeated = "player.seated";
    public const string PlayerUnseated = "player.unseated";

    public static readonly IReadOnlyList<string> All = [EntityAdded, EntityRemoved, BlockDamaged, BlockDestroyed, PlayerSeated, PlayerUnseated];

    /// <summary>A filter is a full type, or the part before the dot ("block").</summary>
    public static bool Matches(string? filter, string type) =>
        string.IsNullOrEmpty(filter)
        || type.Equals(filter, StringComparison.OrdinalIgnoreCase)
        || (type.Length > filter.Length && type[filter.Length] == '.' && type.StartsWith(filter, StringComparison.OrdinalIgnoreCase));

    /// <summary>What is wrong with a filter, or null.</summary>
    public static string? Validate(string? filter) =>
        All.Any(t => Matches(filter, t)) ? null
            : $"Unknown event type '{filter}'. Use {string.Join(", ", All)}, or only entity, block or player.";
}

public sealed record GameEvent
{
    /// <summary>Position in the event buffer, increasing by one per event. Not related to log marks.</summary>
    public long Seq { get; init; }
    public DateTimeOffset Time { get; init; }
    /// <summary>The agent's server tick counter (see sim.state).</summary>
    public long Tick { get; init; }
    /// <summary>See <see cref="EventTypes"/>.</summary>
    public string Type { get; init; } = "";

    /// <summary>The entity, the block, or the character that sat down or stood up.</summary>
    public string EntityId { get; init; } = "";
    /// <summary>What it is: CubeGrid, Character, ... or a block's type id.</summary>
    public string Kind { get; init; } = "";
    /// <summary>Grid, player or block name.</summary>
    public string? Name { get; init; }

    /// <summary>The grid of the block or seat.</summary>
    public string? GridId { get; init; }
    public string? GridName { get; init; }
    /// <summary>The cell of the block or seat.</summary>
    public int[]? Cell { get; init; }
    /// <summary>The seat of player.seated and player.unseated.</summary>
    public string? SeatId { get; init; }

    /// <summary>Damage dealt, in health points.</summary>
    public double? Amount { get; init; }
    /// <summary>The block's health after the damage, as a share of its maximum (0..1).</summary>
    public double? Health { get; init; }
}

public sealed record EventMark
{
    /// <summary>Pass this as "since" to get only what came after.</summary>
    public long Mark { get; init; }
    public DateTimeOffset Time { get; init; }
}

public sealed record EventsReadParams
{
    /// <summary>Only events after this mark.</summary>
    public long? Since { get; init; }
    /// <summary>A type, or its first part ("block").</summary>
    public string? Type { get; init; }
    /// <summary>Selector of the entity, block, character, seat or grid. Matched against what the event recorded,
    /// so it also finds things that are gone.</summary>
    public string? Entity { get; init; }
    /// <summary>Keep the newest N matches.</summary>
    public int Limit { get; init; } = 100;

    public string? Validate() =>
        Limit <= 0 ? "limit must be > 0." : EventFilterRules.Validate(Type, Entity, Since);
}

public sealed record EventsReadResult
{
    /// <summary>Oldest first.</summary>
    public List<GameEvent> Events { get; init; } = new();
    /// <summary>All matches in the buffer, also those cut off by the limit.</summary>
    public int TotalMatched { get; init; }
    /// <summary>Mark for the next read.</summary>
    public long Mark { get; init; }
    /// <summary>Some events after "since" were already dropped from the agent's buffer.</summary>
    public bool Dropped { get; init; }
    /// <summary>Set when the agent can't watch some of the asked types on this build, so "no events" proves nothing.</summary>
    public string? Warning { get; init; }
}

public sealed record EventsWaitParams
{
    public const int MaxTimeoutMs = 600_000;

    /// <summary>Required. A type, or its first part ("block").</summary>
    public string Type { get; init; } = "";
    /// <summary>See <see cref="EventsReadParams.Entity"/>.</summary>
    public string? Entity { get; init; }
    /// <summary>Only events after this mark. Default: after this call. To not miss an event, take the mark before
    /// doing what causes it.</summary>
    public long? Since { get; init; }
    public int TimeoutMs { get; init; } = 10_000;

    public string? Validate() =>
        string.IsNullOrWhiteSpace(Type) ? $"Give an event type: {string.Join(", ", EventTypes.All)}."
        : TimeoutMs is < 1 or > MaxTimeoutMs ? $"timeoutMs must be 1..{MaxTimeoutMs}."
        : EventFilterRules.Validate(Type, Entity, Since);
}

internal static class EventFilterRules
{
    public static string? Validate(string? type, string? entity, long? since)
    {
        if (EventTypes.Validate(type) is { } problem)
            return problem;
        if (since < 0)
            return "since must be a mark (0 or more).";
        if (entity == null)
            return null;
        try { EntitySelector.Parse(entity); return null; }
        catch (FormatException ex) { return ex.Message; }
    }
}

// ---- screenshot ----

public sealed record ScreenshotParams
{
    /// <summary>Full path of a new .png or .jpg file. Default: a new file in <see cref="DefaultFolder"/>.</summary>
    public string? Path { get; init; }
    public bool HideUi { get; init; }

    /// <summary>%LOCALAPPDATA%\se2-test-framework\screenshots</summary>
    public static string DefaultFolder => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "se2-test-framework", "screenshots");

    public static string NewDefaultPath(DateTime now) =>
        System.IO.Path.Combine(DefaultFolder, $"{now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid().ToString("N")[..4]}.png");

    /// <summary>Checks the path's form only, not the disk.</summary>
    public string? Validate()
    {
        if (Path == null)
            return null;
        if (!System.IO.Path.IsPathFullyQualified(Path))
            return $"'{Path}' is not a full path.";
        // Also keeps out device paths (\\.\, \\?\) and alternate data streams (a.txt:b.png).
        if (Path.StartsWith(@"\\.\", StringComparison.Ordinal) || Path.StartsWith(@"\\?\", StringComparison.Ordinal)
            || Path.IndexOf(':', 2) >= 0 || Path.IndexOfAny(System.IO.Path.GetInvalidPathChars()) >= 0
            || System.IO.Path.GetFileName(Path).IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0)
            return $"'{Path}' is not a usable file path.";
        return System.IO.Path.GetExtension(Path).ToLowerInvariant() is ".png" or ".jpg" ? null
            : "The screenshot's path must end in .png or .jpg.";
    }
}

public sealed record ScreenshotResult
{
    public string Path { get; init; } = "";
    /// <summary>File size in bytes.</summary>
    public long Size { get; init; }
}
