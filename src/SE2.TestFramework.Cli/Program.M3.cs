using System.CommandLine;
using System.Globalization;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Cli;

/// <summary>M3 commands: blocks and power.</summary>
internal static partial class Program
{
    private static async Task<int> BlocksCmd(ParseResult args)
    {
        var query = BlockArgs.List(args);
        using var client = Connect(args);
        var r = await client.ListBlocksAsync(query);
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return 0; }
        Console.WriteLine($"{r.Blocks.Count} of {r.TotalMatched} matching blocks on {r.GridId} \"{r.GridName}\"{(r.Truncated ? " (raise --limit for the rest)" : "")}");
        int typeWidth = Math.Clamp(r.Blocks.Select(b => b.TypeName.Length).DefaultIfEmpty(4).Max(), 4, 40);
        Console.WriteLine($"{"ID",-12} {"TYPE".PadRight(typeWidth)} {"CELL",-14} {"HEALTH",6} {"BUILT",6} {"STATE",-12} NAME");
        foreach (var b in r.Blocks)
        {
            string type = b.TypeName.Length > typeWidth ? b.TypeName[..(typeWidth - 1)] + "~" : b.TypeName;
            Console.WriteLine($"{b.Id,-12} {type.PadRight(typeWidth)} {string.Join(',', b.Cell),-14} {Percent(b.Health),6} {Percent(b.BuildProgress),6} {BlockState(b),-12} {b.CustomName}");
        }
        return 0;
    }

    private static async Task<int> BlockGet(ParseResult args)
    {
        var block = BlockArgs.Get(args);
        using var client = Connect(args);
        return PrintBlock(args, await client.GetBlockAsync(block));
    }

    private static async Task<int> BlockSet(ParseResult args)
    {
        var change = BlockArgs.Set(args);
        using var client = Connect(args);
        return PrintBlock(args, await client.SetBlockAsync(change));
    }

    private static int PrintBlock(ParseResult args, BlockDetails b)
    {
        if (args.GetValue(CommandLine.Json)) { PrintJson(b); return 0; }
        Console.WriteLine($"{b.TypeName} {b.Id}{(b.CustomName != null ? $" \"{b.CustomName}\"" : "")}");
        Console.WriteLine($"type      {b.TypeId}");
        Console.WriteLine($"cell      {string.Join(',', b.Cell)} on grid {b.GridId}");
        Console.WriteLine($"health    {Percent(b.Health)} of {Number(b.MaxHealth)}, built {Percent(b.BuildProgress)}");
        if (BlockState(b) is { Length: > 0 } state)
            Console.WriteLine($"state     {state}{(b.Functional == false ? " (not functional)" : "")}");
        if (b.Note != null)
            Console.WriteLine($"note: {b.Note}");
        foreach (var s in b.Settings)
        {
            string allowed = s.Writable && s.Allowed != null ? $": {string.Join(", ", s.Allowed)}" : "";
            Console.WriteLine($"setting   {s.Name} = {s.Value ?? "null"}  ({s.Type}{(s.Writable ? "" : ", read-only")}{allowed})");
        }
        return 0;
    }

    private static async Task<int> PowerCmd(ParseResult args)
    {
        var p = BlockArgs.Power(args);
        using var client = Connect(args);
        var r = await client.GridPowerAsync(p.Grid, p.On);
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return 0; }
        Console.WriteLine($"grid      {r.GridId} \"{r.GridName}\": {(r.On ? "on" : "off")}");
        foreach (var t in r.Resources)
            Console.WriteLine($"resource  {t.Resource}: {Number(t.Consumed)} used of {Number(t.Available)} available");
        foreach (var s in r.Storage)
            Console.WriteLine($"storage   {s.BlockId} \"{s.CustomName ?? s.TypeName}\" {s.Resource}: {Percent(s.Level)} ({Number(s.Charge)} of {Number(s.MaxCharge)}), flow {Number(s.Flow)}, {s.Mode}");
        if (r.Note != null)
            Console.WriteLine($"note: {r.Note}");
        return 0;
    }

    private static string BlockState(BlockInfo b) => string.Join(", ", new[]
    {
        b.Enabled switch { true => "on", false => "off", _ => null },
        b.Working switch { true => "working", false => "idle", _ => null },
    }.Where(s => s != null));

    private static string Percent(double fraction) => (fraction * 100).ToString("0.#", CultureInfo.InvariantCulture) + "%";
    private static string Number(double n) => n.ToString("0.###", CultureInfo.InvariantCulture);
}
