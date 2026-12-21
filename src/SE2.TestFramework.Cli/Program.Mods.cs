using System.CommandLine;
using SE2.TestFramework.Client;
using SE2.TestFramework.Mods;
using SE2.TestFramework.Protocol;
using static SE2.TestFramework.Cli.CommandLine;

namespace SE2.TestFramework.Cli;

/// <summary>Commands for content mods. lint only reads files; check needs the game with the mod.</summary>
internal static partial class Program
{
    private static readonly Option<string> GameDir = Text("--game", "folder", "The SpaceEngineers2 folder (default: the Steam install)");

    private static Command ModCommand() =>
        Command("mod", "Test a content mod: its files, or the mod in the running game", _ => throw new FormatException("mod needs lint or check."),
            Command("lint", "Find broken files in a content mod; exit code 1 if there are errors", ModLintCmd,
                WordsArgument("folder", "The mod's folder, the one with the .vrgproj file"), GameDir),
            Command("check", "Build every block and use every item of a mod in a throwaway world; exit code 1 on failures", ModCheckCmd,
                WordsArgument("folder", "The mod's folder; start the game with launch --mod <folder>")));

    /// <summary>The game starts into its menu, and the agent then loads the world with the mods.</summary>
    private static async Task<int> LaunchWithMods(ParseResult args, LaunchOptions options, string[] mods)
    {
        if (options.World != null && options.Scenario != null)
            throw new FormatException("Give a world or a scenario, not both.");
        using var stop = new CtrlC();
        try
        {
            ModLaunch launch = ModLaunch.Prepare(mods, args.GetValue(SessionArgs.SkipLint));
            foreach (string warning in launch.Warnings)
                Console.WriteLine($"warning: {warning}");
            var old = EndpointFile.TryRead(options.EndpointFile);
            using SteamStart? steam = await GameLauncher.StartAsync(launch.Options(options), Console.WriteLine, stop.Token);
            var timeout = TimeSpan.FromSeconds(args.GetValue(SessionArgs.WaitFor) ?? 300);
            DateTime deadline = DateTime.UtcNow + timeout;
            Console.WriteLine($"Waiting up to {timeout.TotalSeconds:0}s for the agent, to load the world with the mods...");
            using var client = await GameLauncher.WaitForAgentAsync(old, options.EndpointFile, timeout, stop.Token, steam: steam);
            Console.WriteLine($"Agent up on port {client.Endpoint.Port} (game {client.Endpoint.GameVersion}). Loading the world.");
            foreach (var p in (await client.ListPluginsAsync()).Skip(1))
                PrintPlugin(p);
            await launch.LoadWorldAsync(client, options.Scenario, options.World, deadline, stop.Token);
            foreach (ModInfo mod in (await client.ListModsAsync()).Active ?? [])
                Console.WriteLine($"mod       {mod.Name} {mod.Version}: active");
            return 0;
        }
        catch (OperationCanceledException) when (stop.Token.IsCancellationRequested) { return Stopped(); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException or TimeoutException or PluginLoadException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static async Task<int> ModCheckCmd(ParseResult args)
    {
        string folder = string.Join(' ', args.Words());
        if (folder.Length == 0)
            throw new FormatException("mod check needs the mod's folder.");
        using var client = Connect(args);
        ModCheckResult r;
        try
        {
            r = await ModCheck.RunAsync(client, folder);
        }
        catch (ModException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
        if (args.GetValue(CommandLine.Json))
            PrintJson(r.ToJson());
        else
        {
            if (r.Problems.Count + r.Warnings.Count + r.Definitions.Count > 0)
                Console.WriteLine(r);
            Console.WriteLine($"{r.Mod ?? Path.GetFileName(r.Folder)}: {r.Definitions.Count} definitions, {r.Failed} failed, {r.Skipped} skipped{(r.Problems.Count > 0 ? $", {r.Problems.Count} problems" : "")}{(r.Warnings.Count > 0 ? $", {r.Warnings.Count} warnings" : "")}");
        }
        return r.Passed ? 0 : 1;
    }

    private static Task<int> ModLintCmd(ParseResult args)
    {
        string folder = string.Join(' ', args.Words());
        if (folder.Length == 0)
            throw new FormatException("mod lint needs the mod's folder.");
        ModLintResult r;
        try
        {
            r = ModLint.Check(folder, new ModLintOptions { GameFolder = args.GetValue(GameDir) });
        }
        catch (DirectoryNotFoundException ex)
        {
            throw new FormatException(ex.Message);
        }

        int errors = r.Errors.Count(), warnings = r.Warnings.Count();
        if (args.GetValue(CommandLine.Json))
            PrintJson(ModLintJson(r));
        else
        {
            foreach (ModProblem problem in r.Problems)
                Console.WriteLine(problem);
            Console.WriteLine($"{r.Mod.Name ?? Path.GetFileName(r.Mod.Folder)}: {r.Mod.Definitions.Count} definitions, {errors} errors, {warnings} warnings"
                + (r.GameVersion != null ? $" (checked against game {r.GameVersion})" : ""));
        }
        return Task.FromResult(errors > 0 ? 1 : 0);
    }

    internal static object ModLintJson(ModLintResult r) => new
    {
        r.Mod.Folder,
        r.Mod.Name,
        r.GameVersion,
        Definitions = r.Mod.Definitions.Count,
        Errors = r.Errors.Count(),
        Warnings = r.Warnings.Count(),
        Problems = r.Problems.Select(p => new { Severity = p.Severity.ToString().ToLowerInvariant(), p.Code, p.File, p.Line, p.Message }),
    };
}
