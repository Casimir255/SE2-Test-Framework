using System.CommandLine;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Cli;

/// <summary>M3 commands: game events and screenshots.</summary>
internal static partial class Program
{
    private static async Task<int> EventsCmd(ParseResult args)
    {
        var p = EventArgsParser.Read(args);
        using var client = Connect(args);
        var r = await client.ReadEventsAsync(p);
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return 0; }
        if (r.Warning != null)
            Console.WriteLine($"warning: {r.Warning}");
        if (r.Dropped)
            Console.WriteLine("(some older events were already dropped)");
        Console.WriteLine($"{(r.TotalMatched > r.Events.Count ? $"newest {r.Events.Count} of " : "")}{r.TotalMatched} events (mark {r.Mark})");
        r.Events.ForEach(PrintEvent);
        return 0;
    }

    private static async Task<int> EventsMark(ParseResult args)
    {
        using var client = Connect(args);
        var m = await client.MarkEventsAsync();
        if (args.GetValue(CommandLine.Json)) PrintJson(m);
        else Console.WriteLine(m.Mark);
        return 0;
    }

    private static async Task<int> EventsWait(ParseResult args)
    {
        var p = EventArgsParser.Wait(args);
        using var client = Connect(args);
        var e = await client.WaitForEventAsync(p);
        if (args.GetValue(CommandLine.Json)) PrintJson(e);
        else PrintEvent(e);
        return 0;
    }

    private static async Task<int> Screenshot(ParseResult args)
    {
        var p = EventArgsParser.Screenshot(args);
        using var client = Connect(args);
        var r = await client.TakeScreenshotAsync(p.Path, p.HideUi);
        if (args.GetValue(CommandLine.Json)) PrintJson(r);
        else Console.WriteLine($"{r.Path} ({r.Size} bytes)");
        return 0;
    }

    private static void PrintEvent(GameEvent e)
    {
        string line = $"{e.Seq,7} {e.Time:HH:mm:ss.fff} {e.Type,-15} {e.EntityId} {e.Kind}{(e.Name != null ? $" \"{e.Name}\"" : "")}";
        if (e.SeatId != null)
            line += $", seat {e.SeatId}";
        if (e.Cell != null)
            line += $" at {string.Join(',', e.Cell)}";
        if (e.GridId != null)
            line += $" of {e.GridId} \"{e.GridName}\"";
        if (e.Amount is { } amount)
            line += $": {Number(amount)} damage, health {Number((e.Health ?? 0) * 100)}%";
        Console.WriteLine(line);
    }
}
