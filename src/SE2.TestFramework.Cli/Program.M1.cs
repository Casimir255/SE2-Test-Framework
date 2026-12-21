using System.CommandLine;
using SE2.TestFramework.Client;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Cli;

/// <summary>M1 commands: lookups, simulation, waits, grids, worlds.</summary>
internal static partial class Program
{
    private static void PrintEntity(EntityInfo e, string label = "")
    {
        string name = e.DisplayName is { } n ? $" \"{n}\"" : "";
        Console.WriteLine($"{label}{e.TypeName} {e.Id}{name} at {e.Position}");
        if (e.Velocity is { } v)
            Console.WriteLine($"{new string(' ', label.Length)}velocity {v} ({Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z):0.###} m/s)");
        if (e.Components != null)
            Console.WriteLine($"{new string(' ', label.Length)}components: {string.Join(", ", e.Components)}");
    }

    private static async Task<int> Player(ParseResult args)
    {
        using var client = Connect(args);
        return PrintPlayer(args, await client.GetPlayerAsync());
    }

    private static int PrintPlayer(ParseResult args, PlayerInfo p)
    {
        if (args.GetValue(CommandLine.Json)) { PrintJson(p); return 0; }
        Console.WriteLine($"player    {p.Name ?? "(unknown)"}");
        if (p.Character != null) PrintEntity(p.Character, "character ");
        else Console.WriteLine("character none (dead or respawning?)");
        if (p.Seated && p.Controlled != null)
        {
            PrintEntity(p.Controlled, "seat      ");
            if (p.SeatGrid != null) PrintEntity(p.SeatGrid, "grid      ");
        }
        return 0;
    }

    private static async Task<int> Get(ParseResult args)
    {
        string sel = EntityArgs.Entity(args, "get");
        using var client = Connect(args);
        var e = await client.GetEntityAsync(sel, args.GetValue(EntityArgs.Components));
        if (args.GetValue(CommandLine.Json)) { PrintJson(e); return 0; }
        PrintEntity(e);
        return 0;
    }

    private static async Task<int> Delete(ParseResult args)
    {
        string sel = EntityArgs.Entity(args, "delete");
        using var client = Connect(args);
        var r = await client.DeleteEntityAsync(sel);
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return 0; }
        Console.WriteLine($"deleted {r.Deleted} grid(s): {string.Join(", ", r.Ids)}");
        return 0;
    }

    private static Task<int> SimStep(ParseResult args)
    {
        int frames = SessionArgs.Frames(args);
        return Sim(args, client => client.StepAsync(frames));
    }

    private static async Task<int> Sim(ParseResult args, Func<Se2Client, Task<SimState>> call)
    {
        using var client = Connect(args);
        SimState s = await call(client);
        if (args.GetValue(CommandLine.Json)) { PrintJson(s); return 0; }
        Console.WriteLine($"{(s.Paused ? "paused" : "running")}, tick {s.Tick}{(s.Note != null ? $" ({s.Note})" : "")}");
        return 0;
    }

    private static async Task<int> Wait(ParseResult args)
    {
        var wait = EntityArgs.Wait(args);
        using var client = Connect(args);
        var r = await client.WaitUntilAsync(wait.Condition, wait.TimeoutMs);
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return r.Met ? 0 : 1; }
        Console.WriteLine(r.Met
            ? $"met after {r.ElapsedMs} ms ({r.Ticks} ticks): {r.Detail}"
            : $"not met after {r.ElapsedMs} ms ({r.Ticks} ticks){(r.LastValue is { } v ? $", last value {v:0.###}" : "")}: {r.Detail}");
        return r.Met ? 0 : 1;
    }

    private static async Task<int> BlueprintsCreate(ParseResult args)
    {
        var (selector, name) = EntityArgs.CreateBlueprint(args);
        using var client = Connect(args);
        var r = await client.CreateBlueprintAsync(selector, name);
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return 0; }
        Console.WriteLine($"saved blueprint '{r.Name}' (key {r.Key})");
        return 0;
    }

    private static async Task<int> BlueprintsList(ParseResult args)
    {
        using var client = Connect(args);
        var list = await client.ListBlueprintsAsync();
        if (args.GetValue(CommandLine.Json)) { PrintJson(list); return 0; }
        Console.WriteLine($"{list.Count} blueprints");
        foreach (var b in list)
            Console.WriteLine($"{b.Key,-36} {(b.Name != b.Key ? b.Name : ""),-30} {b.Source,-8} {b.Blocks,6} blocks {b.Pcu,7} PCU");
        return 0;
    }

    private static async Task<int> Spawn(ParseResult args)
    {
        var create = EntityArgs.NewGrid(args);
        var spawn = create == null ? EntityArgs.Spawn(args) : null;
        using var client = Connect(args);
        var r = create != null ? await client.CreateGridAsync(create) : await client.SpawnGridAsync(spawn!);
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return 0; }
        foreach (var g in r.Grids)
            PrintEntity(g, "spawned ");
        if (r.Note != null)
            Console.WriteLine($"note: {r.Note}");
        return 0;
    }

    private static async Task<int> WorldList(ParseResult args)
    {
        using var client = Connect(args);
        var l = await client.ListWorldsAsync();
        if (args.GetValue(CommandLine.Json)) { PrintJson(l); return 0; }
        Console.WriteLine("saves (world load <key>):");
        foreach (var w in l.Saves)
            Console.WriteLine($"  {w.Key,-40} {(w.Name != w.Key ? w.Name : ""),-30} {w.LastModified:yyyy-MM-dd HH:mm}");
        Console.WriteLine("scenarios (world create <key>):");
        foreach (var w in l.Scenarios)
            Console.WriteLine($"  {w.Key}");
        return 0;
    }

    private static Task<int> WorldState(ParseResult args) => World(args, client => client.GetWorldStateAsync());

    private static Task<int> WorldLoad(ParseResult args)
    {
        var load = WorldSetupArgs.Load(args);
        return World(args, client => client.LoadWorldAsync(load));
    }

    private static Task<int> WorldCreate(ParseResult args)
    {
        var create = WorldSetupArgs.Create(args);
        return World(args, client => client.CreateWorldAsync(create));
    }

    private static Task<int> WorldUnload(ParseResult args) => World(args, client => client.UnloadWorldAsync(args.GetValue(SessionArgs.Force)));

    private static async Task<int> World(ParseResult args, Func<Se2Client, Task<WorldStateResult>> call)
    {
        using var client = Connect(args);
        WorldStateResult s = await call(client);
        if (args.GetValue(CommandLine.Json)) { PrintJson(s); return 0; }
        Console.WriteLine(s.WorldName != null ? $"{s.State}: {s.WorldName}{(s.LoadedByAgent ? " (loaded by the agent, autosave off)" : "")}" : s.State);
        if (s.Mode != null)
            Console.WriteLine($"mode: {s.Mode}");
        if (s.Mods != null)
            Console.WriteLine($"mods: {(s.Mods.Count > 0 ? string.Join(", ", s.Mods.Select(m => m.Name)) : "none")}");
        if (s.Note != null)
            Console.WriteLine($"note: {s.Note}");
        if (s.StartProblem != null)
            Console.WriteLine($"problem: {s.StartProblem}");
        return 0;
    }
}
