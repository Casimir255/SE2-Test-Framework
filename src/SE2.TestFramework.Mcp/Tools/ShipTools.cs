using System.ComponentModel;
using ModelContextProtocol.Server;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Mcp.Tools;

public enum GridSwitch { Power, Dampeners, Static }

/// <summary>Ships and how grids move.</summary>
internal sealed class ShipTools(GameSession game)
{
    [McpServerTool(Name = "ship_get", ReadOnly = true)]
    [Description("A grid's mass (kg), motion, dampeners, pilot, thrust per direction (N) and running ship_control.")]
    public async Task<string> Get([Description(Args.Grid)] string grid, CancellationToken ct)
    {
        using var client = game.Connect();
        return Reply.Json(await client.GetShipAsync(grid, ct));
    }

    [McpServerTool(Name = "ship_control", Destructive = false)]
    [ChangesWorld]
    [Description("Flies a grid that has no pilot, with its own thrusters and gyroscopes along the grid's axes, and returns when done. Needs power and fuel.")]
    public async Task<string> Control(
        [Description(Args.Grid)] string grid,
        [Description("Thrust from -1 (backward) to 1")] double? forward = null,
        [Description("Thrust from -1 (left) to 1")] double? right = null,
        [Description("Thrust from -1 (down) to 1")] double? up = null,
        [Description("rad/s, + is nose up")] double? pitch = null,
        [Description("rad/s, + is nose right")] double? yaw = null,
        [Description("rad/s, + is roll right")] double? roll = null,
        [Description("How long to hold it, 60 a second (default 60, at most 3600)")] int ticks = ShipControlParams.DefaultTicks,
        CancellationToken ct = default)
    {
        bool move = (forward ?? right ?? up) != null, turn = (pitch ?? yaw ?? roll) != null;
        if (!move && !turn)
            throw new ToolException("Give a thrust (forward, right, up) or a turn rate (pitch, yaw, roll).");
        var control = new ShipControlParams
        {
            Grid = Args.Selector(grid),
            // A grid's z axis points backward.
            Move = move ? new Vec3(right ?? 0, up ?? 0, 0 - (forward ?? 0)) : null,
            Rotate = turn ? new TurnRate(pitch ?? 0, yaw ?? 0, roll ?? 0) : null,
            Ticks = ticks,
        };
        using var client = game.Connect();
        return Reply.Json(await client.ControlShipAsync(control, ct));
    }

    [McpServerTool(Name = "ship_stop", Destructive = false, Idempotent = true)]
    [ChangesWorld]
    [Description("Ends a running ship_control. The ship keeps its speed unless dampeners are on.")]
    public async Task<string> Stop([Description(Args.Grid)] string grid, CancellationToken ct)
    {
        using var client = game.Connect();
        return Reply.Json(await client.StopShipAsync(grid, ct));
    }

    [McpServerTool(Name = "grid_velocity", Destructive = false, Idempotent = true)]
    [ChangesWorld("linear", "angular")]
    [Description("Shows a grid's velocity, or sets it directly, without thrusters.")]
    public async Task<string> Velocity(
        [Description(Args.Grid)] string grid,
        [Description("Set \"x,y,z\" in m/s, world axes")] string? linear = null,
        [Description("Set \"x,y,z\" in rad/s around each world axis")] string? angular = null,
        CancellationToken ct = default)
    {
        Vec3? l = Args.Vector(linear, "linear"), a = Args.Vector(angular, "angular");
        using var client = game.Connect();
        return Reply.Json(await client.GridVelocityAsync(grid, l, a, ct));
    }

    [McpServerTool(Name = "grid_switch", Destructive = false, Idempotent = true)]
    [ChangesWorld("on")]
    [Description("Shows or changes one switch of a grid: power (also lists resources, batteries and tanks), inertia dampeners, or static (a station that can't move).")]
    public async Task<string> Switch(
        [Description(Args.Grid)] string grid,
        [Description("Which one")] GridSwitch what,
        [Description("Switch it on or off (leave out to only read)")] bool? on = null,
        CancellationToken ct = default)
    {
        using var client = game.Connect();
        return what switch
        {
            GridSwitch.Power => Reply.Json(await client.GridPowerAsync(grid, on, ct)),
            GridSwitch.Dampeners => Reply.Json(await client.ShipDampenersAsync(grid, on, ct)),
            _ => Reply.Json(await client.GridStaticAsync(grid, on, ct)),
        };
    }
}
