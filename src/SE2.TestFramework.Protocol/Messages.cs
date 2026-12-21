namespace SE2.TestFramework.Protocol;

/// <summary>World-space vector in metres. Plain doubles, so no game math types cross the wire.</summary>
public sealed record Vec3(double X, double Y, double Z)
{
    public static readonly Vec3 Zero = new(0, 0, 0);
    public double DistanceTo(Vec3 o)
    {
        double dx = X - o.X, dy = Y - o.Y, dz = Z - o.Z;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    /// <summary>Parses "x,y,z" (invariant culture).</summary>
    public static Vec3 Parse(string s)
    {
        var parts = s.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length != 3)
            throw new FormatException($"Expected x,y,z but got '{s}'.");
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        return new Vec3(double.Parse(parts[0], ci), double.Parse(parts[1], ci), double.Parse(parts[2], ci));
    }

    public override string ToString() => FormattableString.Invariant($"({X:0.###}, {Y:0.###}, {Z:0.###})");
}

/// <summary>Rotation quaternion.</summary>
public sealed record Quat(double X, double Y, double Z, double W)
{
    public static readonly Quat Identity = new(0, 0, 0, 1);
}

// ---- agent.ping ----

public sealed record PingResult
{
    public string AgentVersion { get; init; } = "";
    public string ProtocolVersion { get; init; } = ProtocolInfo.Version;
    public string GameVersion { get; init; } = "";
    public bool WorldLoaded { get; init; }
    public bool ClientSession { get; init; }
    public bool ServerSession { get; init; }
    /// <summary>SE2Core feature name -> ON/OFF reason. Shows which methods this game build supports.</summary>
    public Dictionary<string, string>? Features { get; init; }
}

// ---- entities.query ----

public sealed record EntitiesQueryParams
{
    /// <summary>Case-insensitive substring of the entity's type label (CubeGrid, Character, Voxel...),
    /// or "component:&lt;ExactComponentName&gt;" to match a component.</summary>
    public string? TypeContains { get; init; }
    /// <summary>Centre of the search sphere; needs <see cref="Radius"/>.</summary>
    public Vec3? Near { get; init; }
    public double? Radius { get; init; }
    public int Limit { get; init; } = 200;
    /// <summary>Include component type names per entity (bigger replies).</summary>
    public bool IncludeComponents { get; init; }
    /// <summary>Also list child entities (every block of a grid is its own entity). Off by default.</summary>
    public bool IncludeChildren { get; init; }
    /// <summary>Only entities matching this selector (id:, name:, player:local).</summary>
    public string? Selector { get; init; }
}

public sealed record EntityInfo
{
    public string Id { get; init; } = "";
    public string TypeName { get; init; } = "";
    public string? DisplayName { get; init; }
    public Vec3 Position { get; init; } = Vec3.Zero;
    public double? Distance { get; init; }
    /// <summary>Filled by entities.get (and player.get); omitted from query results.</summary>
    public Quat? Orientation { get; init; }
    /// <summary>Linear velocity in m/s, when the entity has a rigid body (entities.get).</summary>
    public Vec3? Velocity { get; init; }
    public string[]? Components { get; init; }
}

public sealed record EntitiesQueryResult
{
    public List<EntityInfo> Entities { get; init; } = new();
    /// <summary>Matches before <see cref="EntitiesQueryParams.Limit"/> was applied.</summary>
    public int TotalMatched { get; init; }
    /// <summary>The scan stopped at its per-tick time budget; counts cover only what was scanned.</summary>
    public bool Truncated { get; init; }
    /// <summary>Which session was read ("server" in single player).</summary>
    public string Session { get; init; } = "";
}

// ---- player.teleport ----

public sealed record TeleportParams
{
    /// <summary>Target world position. Give this or <see cref="To"/>.</summary>
    public Vec3? Position { get; init; }
    /// <summary>Teleport to another entity (selector), plus <see cref="Offset"/>.</summary>
    public string? To { get; init; }
    /// <summary>World-space offset added to the target (both forms).</summary>
    public Vec3? Offset { get; init; }
    public Quat? Orientation { get; init; }
}

public sealed record TeleportResult
{
    public bool Ok { get; init; }
    /// <summary>Position before, when the agent could read it.</summary>
    public Vec3? Before { get; init; }
    /// <summary>Position the game reports after the teleport settled (or the last one seen).</summary>
    public Vec3? After { get; init; }
    /// <summary>Type of the entity that was moved (the character, or the ship it is seated in).</summary>
    public string? Entity { get; init; }
    public string? Note { get; init; }
}
