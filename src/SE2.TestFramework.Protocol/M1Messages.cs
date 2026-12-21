namespace SE2.TestFramework.Protocol;

// ---- entities.get / entities.delete ----

public sealed record EntitySelectorParams
{
    /// <summary>id:&lt;idx:ver&gt;, name:&lt;grid or player name&gt; or player:local.</summary>
    public string Selector { get; init; } = "";
    public bool IncludeComponents { get; init; }
}

public sealed record DeleteResult
{
    /// <summary>Entities removed (a ship with subgrids counts each grid).</summary>
    public int Deleted { get; init; }
    public List<string> Ids { get; init; } = new();
}

// ---- player.get ----

public sealed record PlayerInfo
{
    public string? Name { get; init; }
    /// <summary>The player's character (null while dead/respawning).</summary>
    public EntityInfo? Character { get; init; }
    /// <summary>What the player controls at the bottom of the control stack: the character, or a seat/cockpit.</summary>
    public EntityInfo? Controlled { get; init; }
    public bool Seated { get; init; }
    /// <summary>The grid of the seat or cockpit, when seated.</summary>
    public EntityInfo? SeatGrid { get; init; }
}

// ---- sim.* ----

public sealed record SimStepParams
{
    /// <summary>The most the agent steps in one call.</summary>
    public const int MaxFrames = 3600;

    public int Frames { get; init; } = 1;
}

public sealed record SimState
{
    public bool Paused { get; init; }
    /// <summary>Server simulation ticks counted by the agent since it started (monotonic).</summary>
    public long Tick { get; init; }
    /// <summary>Simulation speed multiplier, when the game exposes one.</summary>
    public double? Speed { get; init; }
    public string? Note { get; init; }
}

// ---- wait.until ----

public static class WaitKinds
{
    /// <summary>The selector resolves to an entity.</summary>
    public const string Exists = "exists";
    /// <summary>The selector no longer resolves.</summary>
    public const string Gone = "gone";
    /// <summary>Entity within <see cref="WaitCondition.Radius"/> of <see cref="WaitCondition.Point"/>.</summary>
    public const string Near = "near";
    /// <summary>Entity speed (m/s) at or below <see cref="WaitCondition.MaxSpeed"/>.</summary>
    public const string Slow = "slow";
    /// <summary>Entity speed (m/s) at or above <see cref="WaitCondition.MinSpeed"/>.</summary>
    public const string Fast = "fast";

    public static readonly string[] All = [Exists, Gone, Near, Slow, Fast];
}

public sealed record WaitCondition
{
    public string Kind { get; init; } = WaitKinds.Exists;
    public string Entity { get; init; } = "";
    public Vec3? Point { get; init; }
    public double? Radius { get; init; }
    public double? MaxSpeed { get; init; }
    public double? MinSpeed { get; init; }

    /// <summary>Checks the fields each kind needs; null when valid, else the problem.</summary>
    public string? Validate()
    {
        if (!WaitKinds.All.Contains(Kind))
            return $"Unknown condition '{Kind}'. Use one of: {string.Join(", ", WaitKinds.All)}.";
        if (!EntitySelector.TryParse(Entity, out _))
            return $"'{Entity}' is not an entity selector.";
        return Kind switch
        {
            WaitKinds.Near when Point == null || Radius is not > 0 => "near needs point and radius > 0.",
            WaitKinds.Slow when MaxSpeed is not >= 0 => "slow needs maxSpeed >= 0.",
            WaitKinds.Fast when MinSpeed is not > 0 => "fast needs minSpeed > 0.",
            _ => null,
        };
    }
}

public sealed record WaitParams
{
    public WaitCondition Condition { get; init; } = new();
    public int TimeoutMs { get; init; } = 10_000;
}

public sealed record WaitResult
{
    public bool Met { get; init; }
    public long ElapsedMs { get; init; }
    /// <summary>Server ticks that passed while waiting.</summary>
    public long Ticks { get; init; }
    /// <summary>Last observed value (distance or speed), for diagnostics.</summary>
    public double? LastValue { get; init; }
    public string? Detail { get; init; }
}

// ---- grids.* ----

public sealed record BlueprintInfo
{
    /// <summary>What grids.spawn takes: the blueprint's container id (its folder name).</summary>
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    public int? Blocks { get; init; }
    public int? Pcu { get; init; }
    public DateTimeOffset? LastModified { get; init; }
    /// <summary>local or workshop (see <see cref="ContentSources"/>).</summary>
    public string Source { get; init; } = ContentSources.Local;
    /// <summary>The Steam Workshop item, for workshop blueprints.</summary>
    public string? WorkshopId { get; init; }
}

public sealed record BlueprintCreateParams
{
    /// <summary>The grid to save (selector).</summary>
    public string Selector { get; init; } = "";
    public string Name { get; init; } = "";
}

public sealed record BlueprintCreateResult
{
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
}

public sealed record SpawnParams
{
    /// <summary>Blueprint key or name (see blueprints.list).</summary>
    public string Blueprint { get; init; } = "";
    public Vec3 Position { get; init; } = Vec3.Zero;
    public Quat? Orientation { get; init; }
    /// <summary>Rename the spawned grid (handy for name: selectors).</summary>
    public string? Name { get; init; }
}

public sealed record SpawnResult
{
    public List<EntityInfo> Grids { get; init; } = new();
    public string? Note { get; init; }
}

// ---- world.* ----

public sealed record WorldInfo
{
    /// <summary>"save" or "scenario".</summary>
    public string Kind { get; init; } = "save";
    public string Name { get; init; } = "";
    /// <summary>What world.load / world.create take for this entry.</summary>
    public string Key { get; init; } = "";
    public DateTimeOffset? LastModified { get; init; }
}

public sealed record WorldListResult
{
    public List<WorldInfo> Saves { get; init; } = new();
    public List<WorldInfo> Scenarios { get; init; } = new();
}

public sealed record WorldLoadParams
{
    /// <summary>Save key or name from world.list.</summary>
    public string Save { get; init; } = "";
    /// <summary>creative or survival for the whole world, set once it is loaded. Null: as the world has it.</summary>
    public string? Mode { get; init; }
    /// <summary>
    /// Mods to load with instead of the world's own, by id, Workshop id or name (see mods.list). Null: the world's own
    /// list. Empty: none.
    /// </summary>
    public List<string>? Mods { get; init; }

    public string? Validate() => WorldSetupChecks.Validate(Mode, Mods);
}

public sealed record WorldCreateParams
{
    /// <summary>Scenario key or name from world.list.</summary>
    public string Scenario { get; init; } = "";
    public string? Name { get; init; }
    /// <summary>creative or survival for the whole world, set once it is loaded. Null: as the world has it.</summary>
    public string? Mode { get; init; }
    /// <summary>
    /// Mods to load with instead of the world's own, by id, Workshop id or name (see mods.list). Null: the world's own
    /// list. Empty: none.
    /// </summary>
    public List<string>? Mods { get; init; }

    public string? Validate() => WorldSetupChecks.Validate(Mode, Mods);
}

public sealed record WorldUnloadParams
{
    /// <summary>Also unload a world the agent did not load (the player's own). Unsaved progress is lost.</summary>
    public bool Force { get; init; }
}

public sealed record WorldStateResult
{
    /// <summary>menu, loading, loaded or unloading.</summary>
    public string State { get; init; } = "menu";
    public string? WorldName { get; init; }
    /// <summary>True when the agent loaded this world (autosave off); false for the player's own.</summary>
    public bool LoadedByAgent { get; init; }
    /// <summary>Names this load of the world: another one, also of the same save, has another id. See <see cref="JsonRpcRequest.World"/>.</summary>
    public string? WorldId { get; init; }
    /// <summary>The mode, when the load asked for one.</summary>
    public string? Mode { get; init; }
    /// <summary>The world's active mods, when the load asked for mods.</summary>
    public List<ModInfo>? Mods { get; init; }
    public string? Note { get; init; }
    /// <summary>Why the world the game was started for through Steam was not loaded. Null: it was, or there is none.</summary>
    public string? StartProblem { get; init; }
}
