using System.CommandLine;
using System.Globalization;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Cli;

/// <summary>M3 commands: items and inventories.</summary>
internal static partial class Program
{
    private static async Task<int> ItemsCmd(ParseResult args)
    {
        var query = InventoryArgs.Items(args);
        using var client = Connect(args);
        var r = await client.ListItemTypesAsync(query.NameContains, query.Limit);
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return 0; }
        Console.WriteLine($"{r.Items.Count} of {r.TotalMatched} matching items{(r.Truncated ? " (raise --limit for the rest)" : "")}");
        int nameWidth = Math.Clamp(r.Items.Select(i => i.Name.Length).DefaultIfEmpty(4).Max(), 4, 60);
        Console.WriteLine($"{"NAME".PadRight(nameWidth)} {"MASS",10}  DISPLAY NAME");
        foreach (var i in r.Items)
            Console.WriteLine($"{i.Name.PadRight(nameWidth)} {Quantity(i.Mass),10}  {i.DisplayName}");
        return 0;
    }

    private static async Task<int> InventoryGet(ParseResult args)
    {
        var target = InventoryArgs.Get(args);
        using var client = Connect(args);
        var r = await client.GetInventoryAsync(target);
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return 0; }
        PrintContents("target", r);
        return 0;
    }

    private static async Task<int> InventoryAdd(ParseResult args)
    {
        var p = InventoryArgs.Add(args);
        using var client = Connect(args);
        return PrintChange(args, "added", await client.AddItemsAsync(p));
    }

    private static async Task<int> InventoryRemove(ParseResult args)
    {
        var p = InventoryArgs.Remove(args);
        using var client = Connect(args);
        return PrintChange(args, "removed", await client.RemoveItemsAsync(p));
    }

    private static async Task<int> InventoryMove(ParseResult args)
    {
        var p = InventoryArgs.Move(args);
        using var client = Connect(args);
        return PrintChange(args, "moved", await client.MoveItemsAsync(p));
    }

    private static int PrintChange(ParseResult args, string verb, InventoryChange r)
    {
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return 0; }
        string asked = r.Requested is { } n ? $" of {Quantity(n)}" : "";
        if (r.Items.Count == 0)
            Console.WriteLine($"{verb} 0{asked}");
        foreach (var i in r.Items)
            Console.WriteLine($"{verb} {Quantity(i.Amount)}{asked} {i.DisplayName} ({i.Name})");
        if (r.Note != null)
            Console.WriteLine($"note: {r.Note}");
        if (r.From != null)
            PrintContents("from", r.From);
        if (r.To != null)
            PrintContents("to", r.To);
        return 0;
    }

    private static void PrintContents(string label, InventoryContents c)
    {
        Console.WriteLine($"{label,-9} {c.TargetId} \"{c.TargetName}\"");
        foreach (var i in c.Inventories)
        {
            string title = string.Join(", ", new[] { i.Role, i.Name }.Where(s => !string.IsNullOrEmpty(s)));
            string slots = i.MaxStacks is { } max ? $", {i.Items.Count} of {max} stacks" : "";
            Console.WriteLine($"inventory {i.Index}{(title.Length > 0 ? $" ({title})" : "")}: {Quantity(i.Mass)} of {Quantity(i.MaxMass)} mass, {Percent(i.Fill)}{slots}");
            foreach (var s in i.Items)
                Console.WriteLine($"  {Quantity(s.Amount),12}  {s.DisplayName} ({s.Name})");
        }
    }

    /// <summary>The game counts items and mass in millionths.</summary>
    private static string Quantity(double n) => n.ToString("0.######", CultureInfo.InvariantCulture);
}
