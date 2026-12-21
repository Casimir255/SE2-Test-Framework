using System.CommandLine;
using System.Text;
using SE2.TestFramework.Client;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Cli;

/// <summary>setup: the loader plugin for Steam's Launch Options.</summary>
internal static partial class Program
{
    private static async Task<int> Setup(ParseResult args)
    {
        bool check = args.GetValue(SessionArgs.Check), remove = args.GetValue(SessionArgs.Remove);
        if (check && remove)
            throw new FormatException("Give --check or --remove, not both.");
        string? agentDir = args.GetValue(SessionArgs.AgentDir) ?? GameLauncher.FindAgentDir();
        var setup = new LoaderSetup(SteamWay.Default.Files);
        Encoding before = Console.OutputEncoding;
        try
        {
            // The line has the user's name in it, and old code pages don't know every letter.
            Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            if (check)
                return CheckSetup(setup, agentDir, Console.Out);
            if (remove)
                return RemoveSetup(setup, args.GetValue(SessionArgs.Confirmed), Console.IsInputRedirected ? null : Console.ReadLine, Console.Out);
            if (agentDir == null)
                throw new LaunchException($"Cannot find the repo. Run from the se2-test-framework folder, pass --agent-dir, or set {GameLauncher.AgentDirVariable}.");
            string dll = args.GetValue(SessionArgs.NoBuild) ? LoaderSetup.BuiltDll(agentDir) : await GameLauncher.BuildLoaderAsync(agentDir);
            return InstallSetup(setup, dll, Console.Out);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
        finally { Console.OutputEncoding = before; }
    }

    internal static int InstallSetup(LoaderSetup setup, string dll, TextWriter output)
    {
        output.WriteLine(setup.Install(dll) ? $"Loader installed: {setup.Files.LoaderDll}" : $"The loader is up to date: {setup.Files.LoaderDll}");
        output.WriteLine();
        output.WriteLine("Do this once, by hand. In Steam, right-click Space Engineers 2 > Properties > General > Launch Options, and paste:");
        output.WriteLine();
        output.WriteLine(setup.Files.LaunchOptionsLine);
        output.WriteLine();
        output.WriteLine($"The line is also in {setup.Files.LaunchOptionsFile}");
        output.WriteLine("If there is text already, put the line after it, with a space. If that text has a -plugins: argument, put the line right in front of that one.");
        output.WriteLine("The loader does nothing unless 'se2test launch', a test or the MCP server asks for a run.");
        output.WriteLine("To undo it: delete the line in Steam first, then run 'se2test setup --remove'.");
        return 0;
    }

    internal static int CheckSetup(LoaderSetup setup, string? agentDir, TextWriter output)
    {
        if (!setup.Installed)
        {
            output.WriteLine($"The loader is not installed ({setup.Files.LoaderDll}). Run 'se2test setup'.");
            output.WriteLine("If its line is still in Steam's Launch Options, delete it there, or the game does not start.");
            return 1;
        }
        output.WriteLine($"Loader installed: {setup.Files.LoaderDll}");
        if (agentDir != null && setup.IsOutdated(agentDir))
            output.WriteLine("It is older than this repo's. Run 'se2test setup' to update it.");
        if (setup.Files.FolderProblem() is { } problem)
        {
            output.WriteLine($"It can't be used: {problem} Run 'se2test setup' again.");
            return 1;
        }
        string? run = setup.LastRun(), last = setup.LastLine();
        output.WriteLine(run != null ? $"Last run through it: {run}" : "No run has gone through it yet.");
        if (last != null && last != run)
            output.WriteLine($"Last line of its log: {last}");
        output.WriteLine("Whether the line is in Steam can't be checked from here. It is:");
        output.WriteLine(setup.Files.LaunchOptionsLine);
        return 0;
    }

    /// <param name="ask">Reads the answer. Null: there is nobody to ask.</param>
    internal static int RemoveSetup(LoaderSetup setup, bool confirmed, Func<string?>? ask, TextWriter output)
    {
        output.WriteLine("IMPORTANT: first delete this line in Steam (right-click Space Engineers 2 > Properties > General > Launch Options):");
        output.WriteLine(setup.Files.LaunchOptionsLine);
        output.WriteLine("With the line but without the loader, the game shows a message about its plugin path and closes.");
        if (!confirmed)
        {
            if (ask == null)
            {
                output.WriteLine("Nothing was deleted. Once the line is gone, run 'se2test setup --remove --yes'.");
                return 1;
            }
            output.Write("Is the line deleted in Steam? Type yes to delete the loader: ");
            if (ask()?.Trim().Equals("yes", StringComparison.OrdinalIgnoreCase) != true)
            {
                output.WriteLine("Nothing was deleted.");
                return 1;
            }
        }
        output.WriteLine(setup.Remove() ? $"Deleted {setup.Files.LoaderFolder}." : "The loader was not installed.");
        return 0;
    }
}
