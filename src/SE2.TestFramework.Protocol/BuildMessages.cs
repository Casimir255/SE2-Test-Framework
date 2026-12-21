namespace SE2.TestFramework.Protocol;

// ---- blocks.types ----

public sealed record BlockTypesParams
{
    /// <summary>Case-insensitive substring of the stable name or the display name.</summary>
    public string? NameContains { get; init; }
    public int Limit { get; init; } = 200;
}

public sealed record BlockType
{
    /// <summary>The block definition's GUID.</summary>
    public string Id { get; init; } = "";
    /// <summary>The same as <see cref="BlockInfo.TypeId"/>: equal in every language and world.</summary>
    public string Name { get; init; } = "";
    /// <summary>What the player sees (localized).</summary>
    public string DisplayName { get; init; } = "";
    /// <summary>Cells along the block's own axes, [x, y, z]. One cell is 0.25 m.</summary>
    public int[] Size { get; init; } = [];
    public double MaxHealth { get; init; }
}

public sealed record BlockTypesResult
{
    public List<BlockType> Types { get; init; } = new();
    /// <summary>Matches before the limit was applied.</summary>
    public int TotalMatched { get; init; }
    /// <summary>There were more matches than the limit.</summary>
    public bool Truncated { get; init; }
}

// ---- blocks.place ----

/// <summary>Directions along a grid's own axes: x right, y up, z backward.</summary>
public static class GridAxes
{
    public const string Forward = "forward", Backward = "backward", Left = "left", Right = "right", Up = "up", Down = "down";

    /// <summary>A direction name, or an axis with its sign: "left", "-x". A FormatException otherwise.</summary>
    public static string Parse(string text) => text.Trim().ToLowerInvariant() switch
    {
        Forward or "-z" => Forward,
        Backward or "+z" or "z" => Backward,
        Left or "-x" => Left,
        Right or "+x" or "x" => Right,
        Up or "+y" or "y" => Up,
        Down or "-y" => Down,
        _ => throw new FormatException($"'{text}' is not a direction: use forward, backward, left, right, up or down (or -z, +z, -x, +x, +y, -y)."),
    };

    public static string Opposite(string direction) => direction switch
    {
        Forward => Backward,
        Backward => Forward,
        Left => Right,
        Right => Left,
        Up => Down,
        Down => Up,
        _ => throw new FormatException($"'{direction}' is not a direction."),
    };

    /// <summary>
    /// Where a block's front and top point. What is left out stays as on the grid; if that can't be (the front points
    /// up, say), the block is pitched there from the grid's own orientation. A FormatException when the two don't fit together.
    /// </summary>
    public static (string Forward, string Up) Orientation(string? forward, string? up)
    {
        string? f = forward == null ? null : Parse(forward), u = up == null ? null : Parse(up);
        f ??= u switch { Forward => Down, Backward => Up, _ => Forward };
        u ??= f switch { Up => Backward, Down => Forward, _ => Up };
        return f != u && f != Opposite(u) ? (f, u)
            : throw new FormatException($"forward {f} and up {u} are on the same axis: they must be at right angles.");
    }
}

public sealed record BlockPlaceParams
{
    /// <summary>The grid (selector).</summary>
    public string Grid { get; init; } = "";
    /// <summary>Stable name, display name or GUID (see blocks.types).</summary>
    public string Type { get; init; } = "";
    /// <summary>Where blocks.get will report the block: its first occupied cell, [x, y, z]. A larger block extends from there
    /// towards + on each axis, whatever its orientation (a block made of several boxes: its first box does).</summary>
    public int[]? Cell { get; init; }
    /// <summary>Where the block's front points along the grid's axes (see <see cref="GridAxes"/>). Default forward.</summary>
    public string? Forward { get; init; }
    /// <summary>Where the block's top points. Default up.</summary>
    public string? Up { get; init; }
    /// <summary>Skip the game's checks: attached to another block, nothing in the way, block limits, ownership.
    /// The cells must be free either way.</summary>
    public bool SkipChecks { get; init; }

    /// <summary>Null when valid, else the problem.</summary>
    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Grid))
            return "Give a grid.";
        if (string.IsNullOrWhiteSpace(Type))
            return "Give a block type.";
        if (Cell is not { Length: 3 })
            return "Give a cell: three whole numbers, [x, y, z].";
        if (Cell.Any(c => c is < -MaxCell or > MaxCell))
            return $"Each part of the cell must be from -{MaxCell} to {MaxCell}.";
        try { GridAxes.Orientation(Forward, Up); }
        catch (FormatException ex) { return ex.Message; }
        return null;
    }

    /// <summary>Only a sanity check: 25 km from the grid's origin.</summary>
    private const int MaxCell = 100_000;
}

public sealed record BlockPlaceResult
{
    public BlockDetails Block { get; init; } = new();
    /// <summary>The orientation the block really has, as direction names along the grid's axes.</summary>
    public string Forward { get; init; } = "";
    public string Up { get; init; } = "";
    public string? Note { get; init; }
}

// ---- blocks.remove, blocks.damage, blocks.repair ----

public sealed record GridPiece
{
    public string Id { get; init; } = "";
    public string? Name { get; init; }
    public int Blocks { get; init; }
}

/// <summary>A grid after it lost a block.</summary>
public sealed record GridAftermath
{
    public string GridId { get; init; } = "";
    public string? GridName { get; init; }
    /// <summary>Blocks the grid still has. The pieces that split off are not counted.</summary>
    public int BlocksLeft { get; init; }
    /// <summary>It was the last block, so the game removed the grid.</summary>
    public bool Gone { get; init; }
    /// <summary>New grids, made of blocks that lost their connection to the rest.</summary>
    public List<GridPiece> SplitOff { get; init; } = new();
}

public sealed record BlockRemoveResult
{
    public string BlockId { get; init; } = "";
    public string TypeName { get; init; } = "";
    public string TypeId { get; init; } = "";
    public GridAftermath Grid { get; init; } = new();
    /// <summary>Set when the state may be out of date.</summary>
    public string? Note { get; init; }
}

public sealed record BlockDamageParams : BlockRef
{
    public const double MaxAmount = 1_000_000_000;

    /// <summary>Health points to take. Give this or <see cref="Fraction"/>.</summary>
    public double? Amount { get; init; }
    /// <summary>The same as a share of the maximum health, above 0 up to 1. The game destroys a block well before zero health.</summary>
    public double? Fraction { get; init; }

    /// <summary>Null when valid, else the problem.</summary>
    public string? ValidateDamage()
    {
        if (Validate() is { } problem)
            return problem;
        if ((Amount != null) == (Fraction != null))
            return "Give either amount or fraction.";
        if (Amount is { } a && a is not (> 0 and <= MaxAmount))
            return FormattableString.Invariant($"amount must be a number above 0, up to {MaxAmount:0}.");
        return Fraction is { } f && f is not (> 0 and <= 1) ? "fraction must be a number above 0, up to 1." : null;
    }
}

public sealed record BlockDamageResult
{
    public string BlockId { get; init; } = "";
    public string TypeName { get; init; } = "";
    public string TypeId { get; init; } = "";
    public double MaxHealth { get; init; }
    /// <summary>0..1 of the maximum health.</summary>
    public double HealthBefore { get; init; }
    /// <summary>0..1. Above 0 even when destroyed: the game destroys a block at its type's own threshold.</summary>
    public double HealthAfter { get; init; }
    public bool Destroyed { get; init; }
    /// <summary>Only when the block was destroyed or something broke off. A damaged block can come loose (landing gear does) and gets a new id.</summary>
    public GridAftermath? Grid { get; init; }
    /// <summary>Set when the state may be out of date.</summary>
    public string? Note { get; init; }
}

public sealed record BlockRepairParams : BlockRef
{
    /// <summary>How much to repair, as a share of a whole block, above 0 up to 1: health first, then build progress.
    /// Leave out to repair and finish the block.</summary>
    public double? Ratio { get; init; }

    /// <summary>Null when valid, else the problem.</summary>
    public string? ValidateRepair() =>
        Validate() ?? (Ratio is { } r && r is not (> 0 and <= 1) ? "ratio must be a number above 0, up to 1." : null);
}

public sealed record BlockRepairResult
{
    public string BlockId { get; init; } = "";
    public string TypeName { get; init; } = "";
    public string TypeId { get; init; } = "";
    public double MaxHealth { get; init; }
    /// <summary>0..1 of the maximum health.</summary>
    public double HealthBefore { get; init; }
    public double HealthAfter { get; init; }
    /// <summary>0..1.</summary>
    public double BuildProgressBefore { get; init; }
    public double BuildProgressAfter { get; init; }
    /// <summary>Why it is not fully repaired although it should be.</summary>
    public string? Note { get; init; }
}

// ---- grids.velocity, grids.static ----

public sealed record GridVelocityParams
{
    /// <summary>Only sanity checks. The world's own limits are lower, and the agent checks those.</summary>
    public const double MaxLinear = 10_000, MaxAngular = 100;

    /// <summary>The grid (selector).</summary>
    public string Grid { get; init; } = "";
    /// <summary>World space, m/s. Leave both out to only read.</summary>
    public Vec3? Linear { get; init; }
    /// <summary>World space, rad/s around each axis.</summary>
    public Vec3? Angular { get; init; }

    /// <summary>Null when valid, else the problem.</summary>
    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Grid))
            return "Give a grid.";
        // "Not at most" rather than "more than", so NaN is refused too.
        if (Linear is { } l && !(l.DistanceTo(Vec3.Zero) <= MaxLinear))
            return FormattableString.Invariant($"linear must be finite numbers, at most {MaxLinear:0} m/s in total.");
        if (Angular is { } a && !(a.DistanceTo(Vec3.Zero) <= MaxAngular))
            return FormattableString.Invariant($"angular must be finite numbers, at most {MaxAngular:0} rad/s in total.");
        return null;
    }
}

public sealed record GridVelocityResult
{
    public string GridId { get; init; } = "";
    public string? GridName { get; init; }
    public bool Static { get; init; }
    /// <summary>World space, m/s. Right after setting it, before the next tick.</summary>
    public Vec3 Linear { get; init; } = Vec3.Zero;
    /// <summary>World space, rad/s.</summary>
    public Vec3 Angular { get; init; } = Vec3.Zero;
    /// <summary>Why the grid may not keep the velocity it was given.</summary>
    public string? Note { get; init; }
}

public sealed record GridStaticParams
{
    /// <summary>The grid (selector).</summary>
    public string Grid { get; init; } = "";
    /// <summary>True: static (a station), false: dynamic. Leave out to only read.</summary>
    public bool? Static { get; init; }

    /// <summary>Null when valid, else the problem.</summary>
    public string? Validate() => string.IsNullOrWhiteSpace(Grid) ? "Give a grid." : null;
}

public sealed record GridStaticResult
{
    public string GridId { get; init; } = "";
    public string? GridName { get; init; }
    public bool Static { get; init; }
    public bool Changed { get; init; }
    public string? Note { get; init; }
}
