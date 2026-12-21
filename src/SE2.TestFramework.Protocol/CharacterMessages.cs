namespace SE2.TestFramework.Protocol;

// ---- character.* ----

/// <summary>Names a character. Used by character.get and character.kill.</summary>
public sealed record CharacterParams
{
    /// <summary>The character (selector). Leave out for the local player's.</summary>
    public string? Character { get; init; }
}

/// <summary>Values for <see cref="CharacterState.Movement"/>.</summary>
public static class CharacterMovements
{
    /// <summary>Dead characters have no movement.</summary>
    public const string None = "none";
    public const string Ground = "ground";
    public const string Jetpack = "jetpack";
    public const string Sitting = "sitting";
}

public sealed record StatValue(double Value, double Max);

public sealed record CharacterState
{
    public string Id { get; init; } = "";
    public string? Name { get; init; }
    public bool Alive { get; init; }
    public Vec3? Position { get; init; }
    public StatValue Health { get; init; } = new(0, 0);
    public StatValue Energy { get; init; } = new(0, 0);
    public StatValue Oxygen { get; init; } = new(0, 0);
    public StatValue Hydrogen { get; init; } = new(0, 0);
    /// <summary>One of <see cref="CharacterMovements"/>.</summary>
    public string Movement { get; init; } = CharacterMovements.None;
    public bool Jetpack { get; init; }
    /// <summary>One of <see cref="DampenerModes"/>.</summary>
    public string Dampeners { get; init; } = DampenerModes.Off;
    /// <summary>The seat's entity id. Null when not sitting.</summary>
    public string? SeatId { get; init; }
    /// <summary>In creative the game itself does not change health, energy, oxygen and hydrogen.</summary>
    public bool Creative { get; init; }
    /// <summary>The player's own god mode, apart from creative.</summary>
    public bool Invulnerable { get; init; }
}

/// <summary>Sets what is given; the rest stays. Nothing changes when one value is out of range.</summary>
public sealed record CharacterSetParams
{
    /// <summary>The character (selector). Leave out for the local player's.</summary>
    public string? Character { get; init; }
    /// <summary>Above 0: character.kill kills.</summary>
    public double? Health { get; init; }
    public double? Energy { get; init; }
    public double? Oxygen { get; init; }
    public double? Hydrogen { get; init; }

    /// <summary>Null when valid. The agent also checks each maximum, which only the game knows.</summary>
    public string? Validate()
    {
        if ((Health ?? Energy ?? Oxygen ?? Hydrogen) == null)
            return "Give health, energy, oxygen or hydrogen.";
        foreach (var (name, value) in new[] { ("health", Health), ("energy", Energy), ("oxygen", Oxygen), ("hydrogen", Hydrogen) })
            if (value is { } v && !(v >= 0 && float.IsFinite((float)v)))
                return $"{name} must be a number from 0 up.";
        // The game stores floats: a tiny health would become 0 there, and kill.
        return Health is { } h && (float)h <= 0 ? $"health must be above 0. {Methods.CharacterKill} kills the character." : null;
    }
}

public sealed record CharacterJetpackParams
{
    /// <summary>The character (selector). Leave out for the local player's.</summary>
    public string? Character { get; init; }
    /// <summary>Switch it on or off. Leave out to only read.</summary>
    public bool? On { get; init; }
}

public sealed record CharacterJetpackResult
{
    public string Id { get; init; } = "";
    public string? Name { get; init; }
    public bool Jetpack { get; init; }
    /// <summary>One of <see cref="CharacterMovements"/>.</summary>
    public string Movement { get; init; } = CharacterMovements.None;
    /// <summary>False when it was that way already, or when only reading.</summary>
    public bool Changed { get; init; }
    public string? Note { get; init; }
}

// ---- player.respawn ----

/// <summary>
/// Respawns the dead local player. The game also does that by itself a few seconds after a death, unless the
/// player has to choose between respawn points; this makes that choice (the nearest one, then the world's spawn).
/// </summary>
public sealed record PlayerRespawnParams
{
    /// <summary>Where to put the new character (world metres). Leave out for the game's own place.</summary>
    public Vec3? Position { get; init; }
    /// <summary>Kill a living character first. Without it, a living player is an error.</summary>
    public bool Force { get; init; }

    /// <summary>The longest the agent takes, in real time.</summary>
    public static readonly TimeSpan LongestRun = TimeSpan.FromSeconds(75);

    public string? Validate() =>
        Position is { } p && !(double.IsFinite(p.X) && double.IsFinite(p.Y) && double.IsFinite(p.Z)) ? "position must be three numbers." : null;
}

public sealed record PlayerRespawnResult
{
    /// <summary>The new character.</summary>
    public CharacterState Character { get; init; } = new();
    /// <summary>The dead character's id. Null when its body was already gone.</summary>
    public string? PreviousId { get; init; }
    /// <summary>True when force killed a living character.</summary>
    public bool Killed { get; init; }
    /// <summary>What did not go as asked.</summary>
    public string? Note { get; init; }
}
