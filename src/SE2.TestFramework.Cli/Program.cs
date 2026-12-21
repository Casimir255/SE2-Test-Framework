using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using SE2.TestFramework.Client;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Cli;

internal static partial class Program
{
    public static async Task<int> Main(string[] argv)
    {
        try
        {
            ParseResult args = CommandLine.Parse(argv);
            return await args.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false, ProcessTerminationTimeout = null });
        }
        catch (Se2RpcException ex)
        {
            Console.Error.WriteLine($"error {ex.Code}: {ex.Message}");
            return 1;
        }
        catch (FormatException ex)
        {
            return UsageError(ex.Message);
        }
    }

    private static int UsageError(string message)
    {
        Console.Error.WriteLine(message);
        Console.Error.WriteLine("Run 'se2test --help' for usage.");
        return 2;
    }

    private static Se2Client Connect(ParseResult args) =>
        Se2Client.FromEndpointFile(args.GetValue(CommandLine.Endpoint), timeout: TimeSpan.FromSeconds(args.GetValue(CommandLine.Timeout) ?? 30));

    private static void PrintJson(object value) => Console.WriteLine(JsonSerializer.Serialize(value, value.GetType(), Json.Indented));

    private static async Task<int> Ping(ParseResult args)
    {
        using var client = Connect(args);
        var r = await client.PingAsync();
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return 0; }
        Console.WriteLine($"agent     {r.AgentVersion} (protocol {r.ProtocolVersion}) on port {client.Endpoint.Port}, pid {client.Endpoint.Pid}");
        Console.WriteLine($"game      {r.GameVersion}");
        Console.WriteLine($"world     {(r.WorldLoaded ? "loaded" : "not loaded")}  (client session: {Yes(r.ClientSession)}, server session: {Yes(r.ServerSession)})");
        if (r.Features != null)
            foreach (var (name, state) in r.Features)
                Console.WriteLine($"feature   {name}: {state}");
        return 0;
    }

    private static async Task<int> Entities(ParseResult args)
    {
        var query = EntityArgs.Query(args);
        using var client = Connect(args);
        var r = await client.QueryEntitiesAsync(query);
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return 0; }

        Console.WriteLine($"{r.Entities.Count} of {r.TotalMatched} matching entities ({r.Session} session){(r.Truncated ? ", scan cut short by its time budget" : "")}");
        int typeWidth = Math.Clamp(r.Entities.Select(e => e.TypeName.Length).DefaultIfEmpty(4).Max(), 4, 40);
        Console.WriteLine($"{"ID",-12} {"TYPE".PadRight(typeWidth)} {"POSITION",-36} {"DIST",9}  NAME");
        foreach (var e in r.Entities)
        {
            string type = e.TypeName.Length > typeWidth ? e.TypeName[..(typeWidth - 1)] + "~" : e.TypeName;
            string dist = e.Distance is { } d ? d.ToString("0.0", CultureInfo.InvariantCulture) : "";
            Console.WriteLine($"{e.Id,-12} {type.PadRight(typeWidth)} {e.Position,-36} {dist,9}  {e.DisplayName}");
            if (e.Components != null)
                Console.WriteLine($"{"",-12}   components: {string.Join(", ", e.Components)}");
        }
        return 0;
    }

    private static async Task<int> Teleport(ParseResult args)
    {
        var p = EntityArgs.Teleport(args);
        using var client = Connect(args);
        TeleportResult r = p.To != null ? await client.TeleportPlayerToAsync(p.To, p.Offset) : await client.TeleportPlayerAsync(p.Position!);
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return r.Ok ? 0 : 1; }
        Console.WriteLine(r.Ok ? $"teleported {r.Before} -> {r.After}" : $"teleport failed: {r.Note}");
        if (r.Ok && r.Note != null)
            Console.WriteLine($"note: {r.Note}");
        return r.Ok ? 0 : 1;
    }

    private static string Yes(bool b) => b ? "yes" : "no";
}

