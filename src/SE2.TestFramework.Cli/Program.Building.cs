using System.CommandLine;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Cli;

/// <summary>M3 commands: block types, placing, removing, damaging and repairing blocks, and a grid's motion.</summary>
internal static partial class Program
{
    private static async Task<int> BlockTypes(ParseResult args)
    {
        var query = BuildArgs.Types(args);
        using var client = Connect(args);
        var r = await client.ListBlockTypesAsync(query.NameContains, query.Limit);
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return 0; }
        Console.WriteLine($"{r.Types.Count} of {r.TotalMatched} matching block types{(r.Truncated ? " (raise --limit for the rest)" : "")}");
        int nameWidth = Math.Clamp(r.Types.Select(t => t.Name.Length).DefaultIfEmpty(4).Max(), 4, 60);
        Console.WriteLine($"{"NAME".PadRight(nameWidth)} {"CELLS",-9} {"HEALTH",10}  DISPLAY NAME");
        foreach (var t in r.Types)
            Console.WriteLine($"{t.Name.PadRight(nameWidth)} {string.Join('x', t.Size),-9} {Number(t.MaxHealth),10}  {t.DisplayName}");
        return 0;
    }

    private static async Task<int> BlockPlace(ParseResult args)
    {
        var place = BuildArgs.Place(args);
        using var client = Connect(args);
        var r = await client.PlaceBlockAsync(place);
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return 0; }
        Console.WriteLine($"placed {r.Block.TypeName} {r.Block.Id} at {string.Join(',', r.Block.Cell)} on grid {r.Block.GridId}, front {r.Forward}, top {r.Up}");
        PrintNote(r.Note);
        return 0;
    }

    private static async Task<int> BlockRemove(ParseResult args)
    {
        var block = BlockArgs.Get(args);
        using var client = Connect(args);
        var r = await client.RemoveBlockAsync(block);
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return 0; }
        Console.WriteLine($"removed {r.TypeName} {r.BlockId}");
        PrintAftermath(r.Grid);
        PrintNote(r.Note);
        return 0;
    }

    private static async Task<int> BlockDamage(ParseResult args)
    {
        var damage = BuildArgs.Damage(args);
        using var client = Connect(args);
        var r = await client.DamageBlockAsync(damage);
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return 0; }
        Console.WriteLine($"{r.TypeName} {r.BlockId}: health {Percent(r.HealthBefore)} -> {Percent(r.HealthAfter)} of {Number(r.MaxHealth)}{(r.Destroyed ? ", destroyed" : "")}");
        if (r.Grid != null)
            PrintAftermath(r.Grid);
        PrintNote(r.Note);
        return 0;
    }

    private static async Task<int> BlockRepair(ParseResult args)
    {
        var repair = BuildArgs.Repair(args);
        using var client = Connect(args);
        var r = await client.RepairBlockAsync(repair);
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return 0; }
        Console.WriteLine($"{r.TypeName} {r.BlockId}: health {Percent(r.HealthBefore)} -> {Percent(r.HealthAfter)} of {Number(r.MaxHealth)}, built {Percent(r.BuildProgressBefore)} -> {Percent(r.BuildProgressAfter)}");
        PrintNote(r.Note);
        return 0;
    }

    private static async Task<int> VelocityCmd(ParseResult args)
    {
        var p = BuildArgs.Velocity(args);
        using var client = Connect(args);
        var r = await client.GridVelocityAsync(p.Grid, p.Linear, p.Angular);
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return 0; }
        Console.WriteLine($"grid      {r.GridId} \"{r.GridName}\"{(r.Static ? " (static)" : "")}");
        Console.WriteLine($"linear    {r.Linear} m/s, {Number(r.Linear.DistanceTo(Vec3.Zero))} in total");
        Console.WriteLine($"angular   {r.Angular} rad/s");
        PrintNote(r.Note);
        return 0;
    }

    private static async Task<int> StaticCmd(ParseResult args)
    {
        var p = BuildArgs.Static(args);
        using var client = Connect(args);
        var r = await client.GridStaticAsync(p.Grid, p.Static);
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return 0; }
        Console.WriteLine($"grid      {r.GridId} \"{r.GridName}\": {(r.Static ? "static" : "dynamic")}{(p.Static != null && !r.Changed ? " (it already was)" : "")}");
        PrintNote(r.Note);
        return 0;
    }

    private static void PrintAftermath(GridAftermath g)
    {
        Console.WriteLine(g.Gone ? $"grid      {g.GridId} \"{g.GridName}\" is gone" : $"grid      {g.GridId} \"{g.GridName}\": {g.BlocksLeft} blocks left");
        foreach (var piece in g.SplitOff)
            Console.WriteLine($"split off {piece.Id} \"{piece.Name}\": {piece.Blocks} blocks");
    }

    private static void PrintNote(string? note)
    {
        if (note != null)
            Console.WriteLine($"note: {note}");
    }
}
