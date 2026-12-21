using System.CommandLine;
using System.Runtime.InteropServices;
using System.Text.Json;
using SE2.TestFramework.Client;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Cli;

/// <summary>M2 commands: launch with plugins, plugin methods, logs and errors.</summary>
internal static partial class Program
{
    private static async Task<int> Launch(ParseResult args)
    {
        var options = SessionArgs.Launch(args);
        if (args.GetValue(SessionArgs.Mod) is { Length: > 0 } mods)
            return await LaunchWithMods(args, options, mods);
        if (args.GetValue(SessionArgs.SkipLint))
            throw new FormatException("--skip-lint goes with --mod.");
        using var stop = new CtrlC();
        try
        {
            // A previous run's endpoint file would make --wait succeed against nothing.
            var old = EndpointFile.TryRead(options.EndpointFile);
            using SteamStart? steam = await GameLauncher.StartAsync(options, Console.WriteLine, stop.Token);
            if (args.GetValue(SessionArgs.WaitFor) is not { } seconds)
            {
                // It says so when the line in Steam is missing, and when Steam never starts the game.
                if (steam != null)
                {
                    await steam.WaitForLoaderAsync(TimeSpan.FromMinutes(5), stop.Token);
                    Console.WriteLine("The game is starting with the agent.");
                }
                return 0;
            }
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(seconds);
            Console.WriteLine($"Waiting up to {seconds:0}s for the agent...");
            using var client = await GameLauncher.WaitForAgentAsync(old, options.EndpointFile, TimeSpan.FromSeconds(seconds), stop.Token, steam: steam);
            Console.WriteLine($"Agent up on port {client.Endpoint.Port} (game {client.Endpoint.GameVersion}).");
            foreach (var p in (await client.ListPluginsAsync()).Skip(1))
                PrintPlugin(p);
            if (options.World == null && options.Scenario == null)
                Console.WriteLine("Load a world, then run 'se2test ping'.");
            // Here the agent loads the world, and only it knows when that failed.
            else if (steam != null)
            {
                try { await GameLauncher.WaitForWorldAsync(client, deadline, stop.Token); }
                catch (TimeoutException) { Console.WriteLine("The world is still loading: see 'se2test world state'."); }
            }
            return 0;
        }
        catch (OperationCanceledException) when (stop.Token.IsCancellationRequested) { return Stopped(); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException or TimeoutException or PluginLoadException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static int Stopped()
    {
        Console.Error.WriteLine("Stopped. A game that is already loading goes on. One that Steam starts later starts normally.");
        return 1;
    }

    /// <summary>Ctrl+C ends the waiting in order, so that a launch can take its request back. The second one ends the program.</summary>
    private sealed class CtrlC : IDisposable
    {
        private readonly CancellationTokenSource _source = new();
        private readonly PosixSignalRegistration _signal;

        public CtrlC() => _signal = PosixSignalRegistration.Create(PosixSignal.SIGINT, context =>
        {
            context.Cancel = !_source.IsCancellationRequested;
            _source.Cancel();
        });

        public CancellationToken Token => _source.Token;

        // The source stays: the signal comes on another thread.
        public void Dispose() => _signal.Dispose();
    }

    private static void PrintPlugin(PluginInfo p)
    {
        Console.WriteLine($"plugin    {p.Name} {p.Version}: {(p.Loaded ? "loaded" : $"NOT LOADED - {p.Error}")}");
        foreach (string m in p.Methods)
            Console.WriteLine($"          method {m}");
        foreach (string m in p.Problems)
            Console.WriteLine($"          problem: {m}");
    }

    private static async Task<int> PluginsCmd(ParseResult args)
    {
        using var client = Connect(args);
        var list = await client.ListPluginsAsync();
        if (args.GetValue(CommandLine.Json)) PrintJson(list);
        else list.ForEach(PrintPlugin);
        return list.All(p => p.Loaded) ? 0 : 1;
    }

    private static async Task<int> Call(ParseResult args)
    {
        var (method, parameters) = SessionArgs.Call(args);
        using var client = Connect(args);
        var result = await client.CallPluginAsync<JsonElement?>(method, parameters);
        Console.WriteLine(result is { } r ? JsonSerializer.Serialize(r, Json.Indented) : "ok");
        return 0;
    }

    private static async Task<int> Mark(ParseResult args)
    {
        using var client = Connect(args);
        var m = await client.MarkAsync(SessionArgs.Label(args));
        if (args.GetValue(CommandLine.Json)) PrintJson(m);
        else Console.WriteLine(m.Mark);
        return 0;
    }

    private static async Task<int> LogCmd(ParseResult args)
    {
        using var client = Connect(args);
        var r = await client.ReadLogAsync(SessionArgs.Log(args));
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return 0; }
        if (r.Dropped > 0)
            Console.WriteLine($"({r.Dropped} older entries were already dropped)");
        foreach (var e in r.Entries)
            Console.WriteLine($"{e.Seq,7} {e.Time:HH:mm:ss.fff} [{e.Source}] {(e.Severity == "Info" ? "" : e.Severity + ": ")}{e.Message}");
        return 0;
    }

    private static async Task<int> Errors(ParseResult args)
    {
        using var client = Connect(args);
        var r = await client.GetErrorsAsync((long)(args.GetValue(SessionArgs.Since) ?? 0), args.GetValue(SessionArgs.Thrown));
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return r.Errors.Count > 0 ? 1 : 0; }
        if (r.Warning != null)
            Console.WriteLine($"warning: {r.Warning}");
        if (r.Dropped)
            Console.WriteLine("(some older errors were already dropped)");
        Console.WriteLine($"{r.Errors.Count} errors (mark {r.Mark})");
        foreach (var e in r.Errors)
            Console.WriteLine($"{e.Seq,7} {e.Time:HH:mm:ss.fff} [{e.Source}] {e.Kind}: {e.Message}");
        return r.Errors.Count > 0 ? 1 : 0;
    }
}
