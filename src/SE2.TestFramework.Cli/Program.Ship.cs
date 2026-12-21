using System.CommandLine;
using System.Globalization;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Cli;

/// <summary>M3 commands: flying ships, and the player's seat.</summary>
internal static partial class Program
{
    private static async Task<int> ShipState(ParseResult args)
    {
        string grid = ShipArgs.Grid(args);
        using var client = Connect(args);
        var s = await client.GetShipAsync(grid);
        if (args.GetValue(CommandLine.Json)) { PrintJson(s); return 0; }
        Console.WriteLine($"grid      {s.GridId} \"{s.GridName}\": {(s.Static ? "static" : s.Anchored ? "dynamic, fixed to something static" : "dynamic")}");
        if (s.Mass is { } mass)
            Console.WriteLine($"mass      {Number(mass)} kg");
        PrintMotion("", s.Motion);
        Console.WriteLine($"dampeners {s.Dampeners}");
        Console.WriteLine($"pilot     {(s.Pilot is { } p ? $"\"{p.PilotName ?? p.PilotId}\" in seat {p.SeatId}" : "none")}");
        if (s.Thrust is { } t)
            Console.WriteLine($"thrust    forward {Force(t.Forward)}, backward {Force(t.Backward)}, left {Force(t.Left)}, right {Force(t.Right)}, up {Force(t.Up)}, down {Force(t.Down)} (kN)");
        if (s.GyroTorque is { } torque)
            Console.WriteLine($"gyros     {Force(torque)} kNm");
        if (s.Control is { } c)
            Console.WriteLine($"control   move {c.Move}, {Turning(c.Rotate)}: {c.TicksHeld} of {c.TicksRequested} ticks");
        return 0;
    }

    private static Task<int> ShipMove(ParseResult args) => ShipControl(args, ShipArgs.Move(args));

    private static Task<int> ShipRotate(ParseResult args) => ShipControl(args, ShipArgs.Rotate(args));

    private static async Task<int> ShipControl(ParseResult args, ShipControlParams p)
    {
        using var client = Connect(args);
        var r = await client.ControlShipAsync(p);
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return 0; }
        Console.WriteLine($"{(r.Stopped ? "stopped" : "done")}: {r.GridId} \"{r.GridName}\", {r.TicksHeld} of {r.TicksRequested} ticks");
        PrintMotion("before", r.Before);
        PrintMotion("after", r.After);
        if (r.Note != null)
            Console.WriteLine($"note: {r.Note}");
        return 0;
    }

    private static async Task<int> ShipStop(ParseResult args)
    {
        string grid = ShipArgs.Grid(args);
        using var client = Connect(args);
        var r = await client.StopShipAsync(grid);
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return 0; }
        Console.WriteLine($"{r.GridId} \"{r.GridName}\": {(r.WasRunning ? $"stopped after {r.TicksHeld} ticks" : "no control was running")}");
        PrintMotion("", r.Motion);
        if (r.Note != null)
            Console.WriteLine($"note: {r.Note}");
        return 0;
    }

    private static async Task<int> ShipDampeners(ParseResult args)
    {
        var p = ShipArgs.Dampeners(args);
        using var client = Connect(args);
        var r = await client.ShipDampenersAsync(p.Grid, p.On);
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return 0; }
        Console.WriteLine($"{r.GridId} \"{r.GridName}\": dampeners {r.Dampeners}{(p.On != null && !r.Changed ? " already" : "")}");
        return 0;
    }

    private static async Task<int> PlayerSit(ParseResult args)
    {
        var seat = BlockArgs.Get(args);
        using var client = Connect(args);
        return PrintPlayer(args, await client.SitAsync(seat));
    }

    private static async Task<int> PlayerStand(ParseResult args)
    {
        using var client = Connect(args);
        return PrintPlayer(args, await client.StandAsync());
    }

    private static void PrintMotion(string label, ShipMotion m)
    {
        if (label.Length > 0)
            Console.WriteLine(label);
        Console.WriteLine($"position  {m.Position}");
        Console.WriteLine($"velocity  {m.Velocity} ({Number(m.Speed)} m/s), along the grid's axes {m.LocalVelocity}");
        Console.WriteLine($"turning   {Turning(m.Turn)} rad/s");
    }

    private static string Turning(TurnRate t) => $"pitch {Number(t.Pitch)}, yaw {Number(t.Yaw)}, roll {Number(t.Roll)}";

    private static string Force(double newtons) => (newtons / 1000).ToString("0.#", CultureInfo.InvariantCulture);
}
