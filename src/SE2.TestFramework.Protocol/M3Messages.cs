using System.Globalization;

namespace SE2.TestFramework.Protocol;

// ---- blocks.* ----

public sealed record BlocksListParams
{
    /// <summary>The grid (selector). Attached subgrids are separate grids and are not included.</summary>
    public string Grid { get; init; } = "";
    /// <summary>Case-insensitive substring of the block's type name or type id.</summary>
    public string? TypeContains { get; init; }
    /// <summary>Case-insensitive substring of the block's custom name.</summary>
    public string? NameContains { get; init; }
    public int Limit { get; init; } = 200;
}

public record BlockInfo
{
    /// <summary>Entity id, "index:version" (changes between world loads).</summary>
    public string Id { get; init; } = "";
    /// <summary>Block type as the player sees it (localized).</summary>
    public string TypeName { get; init; } = "";
    /// <summary>The block definition's file name: the same in every language and world.</summary>
    public string TypeId { get; init; } = "";
    /// <summary>The block's name in the terminal; the type name until renamed. Null for blocks without one (armor).</summary>
    public string? CustomName { get; init; }
    /// <summary>First occupied grid cell, [x, y, z].</summary>
    public int[] Cell { get; init; } = [];
    /// <summary>0..1 of the maximum health.</summary>
    public double Health { get; init; }
    public double MaxHealth { get; init; }
    /// <summary>0..1.</summary>
    public double BuildProgress { get; init; }
    /// <summary>Built and intact enough to work. Null for blocks without functions (armor).</summary>
    public bool? Functional { get; init; }
    /// <summary>Functional, switched on and supplied, on a grid that is switched on. Null for blocks without functions.</summary>
    public bool? Working { get; init; }
    /// <summary>The block's own switch. Null when it has none.</summary>
    public bool? Enabled { get; init; }
}

public sealed record BlocksListResult
{
    public string GridId { get; init; } = "";
    public string? GridName { get; init; }
    public List<BlockInfo> Blocks { get; init; } = new();
    /// <summary>Matches before the limit was applied.</summary>
    public int TotalMatched { get; init; }
    /// <summary>There were more matches than the limit.</summary>
    public bool Truncated { get; init; }
}

/// <summary>Names one block: <see cref="Block"/>, or <see cref="Grid"/> with either <see cref="Cell"/> or <see cref="Name"/>.</summary>
public record BlockRef
{
    /// <summary>The block's entity id (45:1 or id:45:1).</summary>
    public string? Block { get; init; }
    /// <summary>The grid (selector).</summary>
    public string? Grid { get; init; }
    /// <summary>Any cell the block occupies, [x, y, z].</summary>
    public int[]? Cell { get; init; }
    /// <summary>The block's custom name (exact, case-insensitive). Must match one block only.</summary>
    public string? Name { get; init; }

    /// <summary>Null when it names one block, else the problem.</summary>
    public string? Validate()
    {
        bool byGrid = !string.IsNullOrWhiteSpace(Grid);
        if (!string.IsNullOrWhiteSpace(Block))
        {
            if (byGrid || Cell != null || Name != null)
                return "Give either block, or grid with cell or name, not both.";
            return EntitySelector.TryParse(Block, out var sel) && sel!.Kind == SelectorKind.Id
                ? null
                : $"'{Block}' is not a block's entity id (expected e.g. 45:1). To find a block by cell or name, give its grid too.";
        }
        if (!byGrid)
            return "Give a block entity id, or a grid with a cell or a block name.";
        if ((Cell != null) == !string.IsNullOrWhiteSpace(Name))
            return "With a grid, give either cell or name.";
        return Cell is { Length: not 3 } ? "cell needs three whole numbers, [x, y, z]." : null;
    }

    /// <summary>Parses "x,y,z" into a cell.</summary>
    public static int[] ParseCell(string text)
    {
        string[] parts = text.Split(',', StringSplitOptions.TrimEntries);
        var cell = new int[3];
        if (parts.Length != 3)
            throw new FormatException($"Expected a cell x,y,z but got '{text}'.");
        for (int i = 0; i < 3; i++)
            if (!int.TryParse(parts[i], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out cell[i]))
                throw new FormatException($"Expected a cell x,y,z of whole numbers but got '{text}'.");
        return cell;
    }
}

public sealed record BlockSetting
{
    /// <summary>"Component.Property", e.g. "ResourceContainerComponent.Mode".</summary>
    public string Name { get; init; } = "";
    /// <summary>bool, int, float, decimal, string... or the enum's name; "?" at the end when null is allowed.</summary>
    public string Type { get; init; } = "";
    /// <summary>A bool, number or string (enums by name). Null when unset or when the game failed to read it.</summary>
    public object? Value { get; init; }
    /// <summary>blocks.set accepts it. The others are state only the game changes.</summary>
    public bool Writable { get; init; }
    /// <summary>The names an enum accepts.</summary>
    public List<string>? Allowed { get; init; }
}

public sealed record BlockDetails : BlockInfo
{
    public string GridId { get; init; } = "";
    public List<BlockSetting> Settings { get; init; } = new();
    /// <summary>Set when the state may be out of date.</summary>
    public string? Note { get; init; }
}

public sealed record BlockSetParams : BlockRef
{
    /// <summary>Switch the block on or off.</summary>
    public bool? Enabled { get; init; }
    /// <summary>Rename the block.</summary>
    public string? CustomName { get; init; }
    /// <summary>"Component.Property" (or just "Property" when only one component has it) to the new value.
    /// Text is accepted for every type: "true", "0.5", "Discharge".</summary>
    public Dictionary<string, object?>? Settings { get; init; }

    /// <summary>Null when valid, else the problem.</summary>
    public string? ValidateChange()
    {
        if (Validate() is { } problem)
            return problem;
        if (Enabled == null && CustomName == null && Settings is not { Count: > 0 })
            return "Nothing to set: give enabled, customName or settings.";
        return CustomName != null && string.IsNullOrWhiteSpace(CustomName) ? "The new name must not be empty." : null;
    }
}

// ---- grids.power ----

public sealed record GridPowerParams
{
    /// <summary>The grid (selector).</summary>
    public string Grid { get; init; } = "";
    /// <summary>Switch this grid on or off first. Leave out to only read.</summary>
    public bool? On { get; init; }
}

public sealed record ResourceTotal
{
    /// <summary>The game's resource key.</summary>
    public string Resource { get; init; } = "";
    /// <summary>What producers and storage could supply now (a flow rate).</summary>
    public double Available { get; init; }
    /// <summary>What is being used now (a flow rate; charging storage not counted).</summary>
    public double Consumed { get; init; }
}

/// <summary>A battery or tank.</summary>
public sealed record ResourceStorage
{
    public string BlockId { get; init; } = "";
    public string GridId { get; init; } = "";
    public string TypeName { get; init; } = "";
    public string? CustomName { get; init; }
    public string Resource { get; init; } = "";
    public double Charge { get; init; }
    public double MaxCharge { get; init; }
    /// <summary>0..1.</summary>
    public double Level { get; init; }
    /// <summary>Positive while filling, negative while draining.</summary>
    public double Flow { get; init; }
    /// <summary>Auto, Charge or Discharge.</summary>
    public string Mode { get; init; } = "";
}

/// <summary>The switch is this grid's own; totals and storage cover the whole ship (all attached grids).</summary>
public sealed record GridPowerResult
{
    public string GridId { get; init; } = "";
    public string? GridName { get; init; }
    public bool On { get; init; }
    public List<ResourceTotal> Resources { get; init; } = new();
    public List<ResourceStorage> Storage { get; init; } = new();
    public string? Note { get; init; }
}

// ---- items.*, inventory.* ----

public sealed record ItemsTypesParams
{
    /// <summary>Case-insensitive substring of the stable name or the display name.</summary>
    public string? NameContains { get; init; }
    public int Limit { get; init; } = 200;
}

public sealed record ItemType
{
    /// <summary>The item definition's GUID.</summary>
    public string Id { get; init; } = "";
    /// <summary>The item definition's file name: the same in every language and world. Rarely, two items share one.</summary>
    public string Name { get; init; } = "";
    /// <summary>What the player sees (localized).</summary>
    public string DisplayName { get; init; } = "";
    /// <summary>Mass of one unit.</summary>
    public double Mass { get; init; }
    /// <summary>Only whole amounts exist (tools, components); false for ore and the like.</summary>
    public bool WholeOnly { get; init; }
}

public sealed record ItemsTypesResult
{
    public List<ItemType> Items { get; init; } = new();
    /// <summary>Matches before the limit was applied.</summary>
    public int TotalMatched { get; init; }
    /// <summary>There were more matches than the limit.</summary>
    public bool Truncated { get; init; }
}

/// <summary>Whose inventories: a character or block by <see cref="Entity"/>, or a block as in <see cref="BlockRef"/>.</summary>
public sealed record InventoryTarget : BlockRef
{
    /// <summary>player:local, a player's name, or the entity id of a character or block.</summary>
    public string? Entity { get; init; }
    /// <summary>One inventory of the target, as inventory.get numbers them. Leave out for all of them.</summary>
    public int? Index { get; init; }

    /// <summary>Null when it names one target, else the problem.</summary>
    public string? ValidateTarget()
    {
        if (Index < 0)
            return "The inventory index must be 0 or more.";
        if (string.IsNullOrWhiteSpace(Entity))
            return Block == null && Grid == null
                ? "Give a target: entity (player:local, a player's name or an entity id), or a block (block, or grid with cell or name)."
                : Validate();
        if (Block != null || Grid != null || Cell != null || Name != null)
            return "Give either entity or a block, not both.";
        try { EntitySelector.Parse(Entity); }
        catch (FormatException ex) { return ex.Message; }
        return null;
    }
}

/// <summary>Amount checks shared by the inventory calls.</summary>
public static class ItemAmounts
{
    /// <summary>The game counts in millionths.</summary>
    public const double Smallest = 0.000001;
    public const double Largest = 1_000_000_000;

    /// <summary>Null when usable, else the problem.</summary>
    public static string? Validate(double amount) =>
        amount is >= Smallest and <= Largest ? null
            : FormattableString.Invariant($"The amount must be a number from 0.000001 to {Largest:0}, not {amount}.");
}

public sealed record InventoryAddParams
{
    public InventoryTarget Target { get; init; } = new();
    /// <summary>Stable name, display name or GUID (see items.types).</summary>
    public string Item { get; init; } = "";
    public double Amount { get; init; }
    /// <summary>Fail and change nothing unless the whole amount fits.</summary>
    public bool AllOrNothing { get; init; }

    /// <summary>Null when valid, else the problem.</summary>
    public string? Validate()
    {
        if (Target == null)
            return "Give a target.";
        if (Target.ValidateTarget() is { } problem)
            return problem;
        return string.IsNullOrWhiteSpace(Item) ? "Give an item." : ItemAmounts.Validate(Amount);
    }
}

public sealed record InventoryRemoveParams
{
    public InventoryTarget Target { get; init; } = new();
    /// <summary>Stable name, display name or GUID (see items.types).</summary>
    public string? Item { get; init; }
    /// <summary>Leave out to remove all of the item.</summary>
    public double? Amount { get; init; }
    /// <summary>Remove every item instead. Not together with item, amount or allOrNothing.</summary>
    public bool Everything { get; init; }
    /// <summary>Fail and change nothing unless the whole amount is there.</summary>
    public bool AllOrNothing { get; init; }

    /// <summary>Null when valid, else the problem.</summary>
    public string? Validate()
    {
        if (Target == null)
            return "Give a target.";
        if (Target.ValidateTarget() is { } problem)
            return problem;
        if (Everything)
            return Item != null || Amount != null || AllOrNothing ? "Removing everything takes no item, amount or all-or-nothing." : null;
        if (string.IsNullOrWhiteSpace(Item))
            return "Give an item, or ask for everything.";
        return Amount is { } n ? ItemAmounts.Validate(n) : null;
    }
}

public sealed record InventoryMoveParams
{
    public InventoryTarget From { get; init; } = new();
    public InventoryTarget To { get; init; } = new();
    /// <summary>Stable name, display name or GUID (see items.types).</summary>
    public string Item { get; init; } = "";
    /// <summary>Leave out to move all of the item.</summary>
    public double? Amount { get; init; }
    /// <summary>Only move where conveyors connect the two inventories and let the item through.</summary>
    public bool Conveyors { get; init; }
    /// <summary>Fail and change nothing unless the whole amount can move.</summary>
    public bool AllOrNothing { get; init; }

    /// <summary>Null when valid, else the problem.</summary>
    public string? Validate()
    {
        if (From == null || To == null)
            return "Give both from and to.";
        if (From.ValidateTarget() is { } from)
            return $"From: {from}";
        if (To.ValidateTarget() is { } to)
            return $"To: {to}";
        if (string.IsNullOrWhiteSpace(Item))
            return "Give an item.";
        return Amount is { } n ? ItemAmounts.Validate(n) : null;
    }
}

public sealed record ItemCount
{
    /// <summary>The item definition's GUID.</summary>
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public double Amount { get; init; }
}

public sealed record InventoryInfo
{
    public int Index { get; init; }
    /// <summary>What the player sees (localized). Null when the game gives it no name.</summary>
    public string? Name { get; init; }
    /// <summary>"input" or "output" on production blocks, else null.</summary>
    public string? Role { get; init; }
    public double Mass { get; init; }
    public double MaxMass { get; init; }
    /// <summary>Mass of MaxMass, 0..1.</summary>
    public double Fill { get; init; }
    /// <summary>The most stacks it can hold. Null when only the mass counts.</summary>
    public int? MaxStacks { get; init; }
    /// <summary>One entry per stack, in slot order.</summary>
    public List<ItemCount> Items { get; init; } = new();
}

public sealed record InventoryContents
{
    public string TargetId { get; init; } = "";
    public string? TargetName { get; init; }
    public List<InventoryInfo> Inventories { get; init; } = new();
}

/// <summary>What inventory.add, remove or move really did.</summary>
public sealed record InventoryChange
{
    /// <summary>The items added, removed or moved, one entry per type. Empty when nothing changed.</summary>
    public List<ItemCount> Items { get; init; } = new();
    /// <summary>Units added, removed or moved.</summary>
    public double Amount { get; init; }
    /// <summary>What was asked for; null for "all of it".</summary>
    public double? Requested { get; init; }
    /// <summary>Why it was less than asked for.</summary>
    public string? Note { get; init; }
    /// <summary>Where items were taken from, afterwards (remove, move).</summary>
    public InventoryContents? From { get; init; }
    /// <summary>Where items were put, afterwards (add, move).</summary>
    public InventoryContents? To { get; init; }
}

// ---- ship.* ----

/// <summary>Turn rates in rad/s: pitch + is nose up, yaw + is nose right, roll + is clockwise (right side down).</summary>
public sealed record TurnRate(double Pitch, double Yaw, double Roll)
{
    public static readonly TurnRate Zero = new(0, 0, 0);
}

/// <summary>One number per direction, seen along the grid's own axes. A cockpit may face another way than its grid.</summary>
public sealed record SixDirections
{
    public double Forward { get; init; }
    public double Backward { get; init; }
    public double Left { get; init; }
    public double Right { get; init; }
    public double Up { get; init; }
    public double Down { get; init; }
}

/// <summary>Between readable directions and a grid's axes: X right, Y up, Z backward, rotation right-handed.</summary>
public static class ShipAxes
{
    /// <summary>Thrust input as a vector along the grid's axes.</summary>
    public static Vec3 Move(SixDirections d) => new(d.Right - d.Left, d.Up - d.Down, d.Backward - d.Forward);

    /// <summary>A turn rate as an angular velocity along the grid's axes. Turning around +Y and +Z goes left, so those flip.</summary>
    public static Vec3 ToAngular(TurnRate t) => new(t.Pitch, 0 - t.Yaw, 0 - t.Roll);

    public static TurnRate FromAngular(Vec3 v) => new(v.X, 0 - v.Y, 0 - v.Z);

    /// <summary>From the strengths towards + and towards - on each axis.</summary>
    public static SixDirections Directions(Vec3 positive, Vec3 negative) => new()
    {
        Right = positive.X,
        Left = negative.X,
        Up = positive.Y,
        Down = negative.Y,
        Backward = positive.Z,
        Forward = negative.Z,
    };

    /// <summary>The directions a move asks for that have no thrust.</summary>
    public static List<string> WithoutThrust(Vec3 move, SixDirections thrust)
    {
        var missing = new List<string>();
        Check(move.Z < 0, thrust.Forward, "forward");
        Check(move.Z > 0, thrust.Backward, "backward");
        Check(move.X < 0, thrust.Left, "left");
        Check(move.X > 0, thrust.Right, "right");
        Check(move.Y > 0, thrust.Up, "up");
        Check(move.Y < 0, thrust.Down, "down");
        return missing;

        void Check(bool wanted, double available, string name)
        {
            if (wanted && available <= 0)
                missing.Add(name);
        }
    }
}

public sealed record ShipControlParams
{
    public const int DefaultTicks = 60;
    /// <summary>A minute of game time.</summary>
    public const int MaxTicks = 3600;
    /// <summary>Only a sanity check. The world's own turn limit is lower, and the agent checks that one.</summary>
    public const double MaxTurn = 100;

    /// <summary>The grid (selector).</summary>
    public string Grid { get; init; } = "";
    /// <summary>Thrust along the grid's axes, each -1..1: x right, y up, z backward (so forward is -1).</summary>
    public Vec3? Move { get; init; }
    /// <summary>The turn rate the gyroscopes aim for.</summary>
    public TurnRate? Rotate { get; init; }
    /// <summary>Server ticks to hold it, 60 a second.</summary>
    public int Ticks { get; init; } = DefaultTicks;

    /// <summary>Null when valid, else the problem.</summary>
    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Grid))
            return "Give a grid.";
        if (Move == null && Rotate == null)
            return "Give move, rotate or both.";
        if (Move is { } m && !(Within(m.X, 1) && Within(m.Y, 1) && Within(m.Z, 1)))
            return "Each part of move must be a number from -1 to 1.";
        if (Rotate is { } r && !(Within(r.Pitch, MaxTurn) && Within(r.Yaw, MaxTurn) && Within(r.Roll, MaxTurn)))
            return FormattableString.Invariant($"Pitch, yaw and roll must be numbers from -{MaxTurn} to {MaxTurn} (rad/s).");
        return Ticks is >= 1 and <= MaxTicks ? null : $"ticks must be 1 to {MaxTicks}.";
    }

    /// <summary>False for NaN too.</summary>
    private static bool Within(double n, double limit) => Math.Abs(n) <= limit;

    /// <summary>The agent gives up after this long in real time, when the game runs slowly or keeps being paused.</summary>
    public static TimeSpan LongestRun(int ticks) => TimeSpan.FromSeconds(30 + ticks / 10.0);
}

/// <summary>For the ship.* calls that only need the grid.</summary>
public sealed record ShipParams
{
    /// <summary>The grid (selector).</summary>
    public string Grid { get; init; } = "";
}

public sealed record ShipDampenersParams
{
    /// <summary>The grid (selector).</summary>
    public string Grid { get; init; } = "";
    /// <summary>Switch them on or off. Leave out to only read.</summary>
    public bool? On { get; init; }
}

public sealed record ShipMotion
{
    public Vec3 Position { get; init; } = Vec3.Zero;
    public Quat Orientation { get; init; } = Quat.Identity;
    /// <summary>World space, m/s.</summary>
    public Vec3 Velocity { get; init; } = Vec3.Zero;
    /// <summary>The same along the grid's axes: x right, y up, z backward.</summary>
    public Vec3 LocalVelocity { get; init; } = Vec3.Zero;
    public double Speed { get; init; }
    public TurnRate Turn { get; init; } = TurnRate.Zero;
}

public sealed record ShipControlResult
{
    public string GridId { get; init; } = "";
    public string? GridName { get; init; }
    public int TicksRequested { get; init; }
    /// <summary>Ticks simulated with these inputs. Fewer than requested when ship.stop ended it.</summary>
    public int TicksHeld { get; init; }
    public bool Stopped { get; init; }
    public ShipMotion Before { get; init; } = new();
    /// <summary>Right after the last tick, when the inputs went back to zero.</summary>
    public ShipMotion After { get; init; } = new();
    /// <summary>Why the ship may not have done what was asked, e.g. no thrust in that direction.</summary>
    public string? Note { get; init; }
}

public sealed record ShipStopResult
{
    public string GridId { get; init; } = "";
    public string? GridName { get; init; }
    /// <summary>A ship.control was running and has ended.</summary>
    public bool WasRunning { get; init; }
    /// <summary>How long it had run.</summary>
    public int TicksHeld { get; init; }
    public ShipMotion Motion { get; init; } = new();
    public string? Note { get; init; }
}

public static class DampenerModes
{
    public const string On = "on";
    public const string Off = "off";
    /// <summary>On, relative to another entity.</summary>
    public const string Relative = "relative";
}

public sealed record ShipDampenersResult
{
    public string GridId { get; init; } = "";
    public string? GridName { get; init; }
    /// <summary>One of <see cref="DampenerModes"/>.</summary>
    public string Dampeners { get; init; } = DampenerModes.Off;
    public bool Changed { get; init; }
}

public sealed record ShipPilot
{
    public string SeatId { get; init; } = "";
    public string? PilotId { get; init; }
    public string? PilotName { get; init; }
}

/// <summary>A running ship.control.</summary>
public sealed record ShipControlProgress
{
    public Vec3 Move { get; init; } = Vec3.Zero;
    public TurnRate Rotate { get; init; } = TurnRate.Zero;
    public int TicksHeld { get; init; }
    public int TicksRequested { get; init; }
}

public sealed record ShipStateResult
{
    public string GridId { get; init; } = "";
    public string? GridName { get; init; }
    /// <summary>Static grids (stations) can't move.</summary>
    public bool Static { get; init; }
    /// <summary>A dynamic grid fixed to something static, e.g. by landing gear: its thrusters do nothing.</summary>
    public bool Anchored { get; init; }
    /// <summary>kg. Null when the game has none (static grids).</summary>
    public double? Mass { get; init; }
    public ShipMotion Motion { get; init; } = new();
    /// <summary>One of <see cref="DampenerModes"/>.</summary>
    public string Dampeners { get; init; } = DampenerModes.Off;
    /// <summary>Null when nobody flies it. Passengers don't count.</summary>
    public ShipPilot? Pilot { get; init; }
    /// <summary>Newtons, of the thrusters that work right now, in the air or vacuum around the ship.</summary>
    public SixDirections? Thrust { get; init; }
    /// <summary>Newton metres, of the gyroscopes that work right now.</summary>
    public double? GyroTorque { get; init; }
    public ShipControlProgress? Control { get; init; }
}
