using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using SE2.TestFramework.Client;
using SE2.TestFramework.Protocol;
using static SE2.TestFramework.Cli.CommandLine;

namespace SE2.TestFramework.Cli;

/// <summary>Reads the arguments of the launch, sim, world, plugin and log commands. Problems are FormatExceptions (usage errors).</summary>
internal static class SessionArgs
{
    public static readonly Option<string[]> Plugin = Texts("--plugin", "dll", "Plugin to test (repeatable)");
    public static readonly Option<string> Scenario = Text("--scenario", "name", "Start straight into a new world, autosave off");
    public static readonly Option<string> World = Text("--world", "save", "Start straight into a save, autosave off");
    public static readonly Option<string[]> Mod = Texts("--mod", "folder", "Load the world with the content mod in this folder (repeatable; default world EmptyWorld)");
    public static readonly Option<bool> SkipLint = Flag("--skip-lint", "Start also if mod lint finds errors in it");
    public static readonly Option<double?> WaitFor = Number("--wait", "seconds", "Wait until the agent answers ping");
    public static readonly Option<bool> NoBuild = Flag("--no-build", "Use the agent as built before");
    public static readonly Option<string> AgentDir = Text("--agent-dir", "dir", "Folder of the agent");
    public static readonly Option<bool> CrashReports = Flag("--crash-reports", "Let the game send Keen its report on exit (off by default)");

    public static readonly Option<bool> Direct = Flag("--direct", "Start the game with arguments, not through the loader (Steam asks to accept them)");
    public static readonly Option<bool> Check = Flag("--check", "Only tell whether the loader is there and has been used");
    public static readonly Option<bool> Remove = Flag("--remove", "Delete the loader");
    public static readonly Option<bool> Confirmed = Flag("--yes", "With --remove: the line is deleted in Steam, don't ask");

    public static readonly Option<string> WorldName = Text("--name", "name", "Name for the new world");
    public static readonly Option<bool> Force = Flag("--force", "Also unload the player's own world");

    public static readonly Option<double?> Since = Number("--since", "mark", "Only what came after this mark");
    public static readonly Option<double?> Lines = Number("--lines", "n", "Most lines to print (default 50)");
    public static readonly Option<string> Contains = Text("--contains", "text", "Only lines with this text");
    public static readonly Option<string> Source = Text("--source", "game|agent|plugin", "Only lines from this source");
    public static readonly Option<bool> Thrown = Flag("--thrown", "Add exceptions that passed through a tested plugin");

    public static LaunchOptions Launch(ParseResult args) => new()
    {
        Plugins = [.. args.GetValue(Plugin) ?? []],
        World = args.GetValue(World),
        Scenario = args.GetValue(Scenario),
        AgentDir = args.GetValue(AgentDir),
        NoBuild = args.GetValue(NoBuild),
        CrashReports = args.GetValue(CrashReports),
        EndpointFile = args.GetValue(Endpoint),
        Direct = args.GetValue(Direct),
    };

    /// <summary>The words as one text, or null.</summary>
    public static string? Label(ParseResult args) => args.Words() is { Count: > 0 } words ? string.Join(' ', words) : null;

    public static string WorldKey(ParseResult args, string verb, string what) =>
        Label(args) ?? throw new FormatException($"world {verb} needs a {what} (see se2test world list).");

    public static int Frames(ParseResult args) => args.Words() switch
    {
        [] => 1,
        [var n] when int.TryParse(n, NumberStyles.Integer, CultureInfo.InvariantCulture, out int frames) => frames,
        var words => throw new FormatException($"sim step takes a number of frames but got '{string.Join(' ', words)}'."),
    };

    public static (string Method, JsonObject? Parameters) Call(ParseResult args)
    {
        var words = args.Words();
        if (words.Count == 0)
            throw new FormatException("call needs a method, e.g. se2test call myplugin.setSpeed speed=5.");
        var parameters = CallParameters(words.Skip(1));
        return (words[0], parameters.Count > 0 ? parameters : null);
    }

    /// <summary>name=value pairs. A value that is valid JSON (5, true, [1,2]) is sent as that, else as text.</summary>
    private static JsonObject CallParameters(IEnumerable<string> pairs)
    {
        var o = new JsonObject();
        foreach (string pair in pairs)
        {
            int eq = pair.IndexOf('=');
            if (eq <= 0)
                throw new FormatException($"Expected name=value but got '{pair}'.");
            string value = pair[(eq + 1)..];
            JsonNode? node;
            try { node = JsonNode.Parse(value); }
            catch (JsonException) { node = JsonValue.Create(value); }
            o[pair[..eq]] = node;
        }
        return o;
    }

    public static LogReadParams Log(ParseResult args) => new()
    {
        Since = (long?)args.GetValue(Since),
        Limit = (int)(args.GetValue(Lines) ?? 50),
        Contains = args.GetValue(Contains),
        Source = args.GetValue(Source),
    };
}
