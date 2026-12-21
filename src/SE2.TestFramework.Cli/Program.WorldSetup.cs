using System.CommandLine;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Cli;

/// <summary>M3 commands: the world's mode and content mods.</summary>
internal static partial class Program
{
    private static async Task<int> WorldMode(ParseResult args)
    {
        string? mode = WorldSetupArgs.NewMode(args);
        using var client = Connect(args);
        var r = await client.WorldModeAsync(mode, args.GetValue(WorldSetupArgs.Force));
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return 0; }
        Console.WriteLine($"{r.Mode}{(r.CreativePlayers > 0 ? $" ({r.CreativePlayers} player(s) in creative by themselves)" : "")}");
        if (r.Note != null)
            Console.WriteLine($"note: {r.Note}");
        return 0;
    }

    private static async Task<int> ModsCmd(ParseResult args)
    {
        using var client = Connect(args);
        var r = await client.ListModsAsync();
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return 0; }
        Console.WriteLine($"{r.Available.Count} content mods available");
        r.Available.ForEach(PrintMod);
        if (r.Unavailable is { } unavailable)
        {
            Console.WriteLine($"{unavailable.Count} not loadable now");
            unavailable.ForEach(PrintMod);
        }
        if (r.Active is { } active)
        {
            Console.WriteLine($"{active.Count} active in this world");
            active.ForEach(PrintMod);
        }
        if (r.Note != null)
            Console.WriteLine($"note: {r.Note}");
        return 0;
    }

    private static void PrintMod(ModInfo m)
    {
        Console.WriteLine($"  {m.Id,-36} {m.Name,-30} {m.Version ?? "-",-10} {m.Source,-8} {m.WorkshopId ?? m.Path}");
        if (m.Problem != null)
            Console.WriteLine($"    {m.Problem}");
    }
}
