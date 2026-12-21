using System.Text.Json;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Agent;

/// <summary>
/// What this game was started for: from its command line, or from the loader in Steam's Launch Options, which leaves its
/// answer in the process (plain .NET, no game types; linked into the tests).
/// </summary>
public sealed class StartInfo(string[] argv, LoaderStart? loader, Dictionary<string, string>? argumentErrors = null)
{
    private const string PluginsArg = "-plugins:";
    private static StartInfo? _current;

    /// <summary>Not before the main loop runs: until then the loader may still be at work.</summary>
    public static StartInfo Current => _current ??= new(Environment.GetCommandLineArgs(), ReadLoader(), LoaderStart.ReadArgumentErrors());

    /// <summary>Null when the game was started with arguments.</summary>
    public LoaderStart? Loader { get; } = loader;

    private static LoaderStart? ReadLoader()
    {
        try { return LoaderStart.Read(); }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return new LoaderStart { Problem = $"The loader and the agent don't fit together, run 'se2test setup' again: {ex.Message}" };
        }
    }

    /// <summary>The agent and the plugins under test, then others from the command line. Without the loader.</summary>
    public List<string> Plugins()
    {
        var arguments = argv.Where(a => a.StartsWith(PluginsArg, StringComparison.Ordinal))
            .Select(a => a[PluginsArg.Length..].Split(';', StringSplitOptions.RemoveEmptyEntries)).ToList();
        // The game only reads the first such argument. If the loader is in it, the loader adds the others.
        bool all = arguments.FirstOrDefault()?.Any(IsLoader) == true;
        IEnumerable<string> given = arguments.Take(all ? int.MaxValue : 1).SelectMany(a => a);
        if (Loader?.Request is { Agent.Length: > 0 } request)
            given = [request.Agent, .. request.Plugins, .. given];
        return given.Where(p => !IsLoader(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        static bool IsLoader(string path) => Path.GetFileName(path).Equals(LaunchFiles.LoaderName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Why the loader could not load this plugin, or null.</summary>
    public string? PluginError(string path) => Loader?.PluginErrors.GetValueOrDefault(path) ?? argumentErrors?.GetValueOrDefault(path);

    /// <summary>Folders to look for local mods in.</summary>
    public List<string> ModFolders() => [.. (Loader?.Request.ModDirs ?? []).Concat(ModDirs.FromCommandLine(argv)).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>
    /// Whether the first world that came up is the one se2test started the game into. After the loader the agent loads the
    /// world itself, so one that comes up by itself is never that.
    /// </summary>
    public bool IsBootWorld(string? loadedContainerId) => Loader == null && BootWorld.Is(argv, loadedContainerId);
}

/// <summary>What went wrong with a start through the loader (plain .NET, linked into the tests). Any thread.</summary>
public sealed class StartProblems
{
    private volatile string? _unsafe, _world;

    /// <summary>For world.state. Null: nothing.</summary>
    public string? Text => _unsafe ?? _world;

    /// <summary>A protection is missing. Stays for as long as the game runs: no world may be loaded in it.</summary>
    public void NotSafe(string problem) => _unsafe = $"{problem} The agent loads no world in this game. Close it.";

    /// <summary>Only the world of this start did not load. Another one may.</summary>
    public void NotLoaded(string problem) => _world = $"The world was not loaded: {problem}";

    /// <summary>Before each load. Throws if this game must not load any.</summary>
    public void BeforeLoad()
    {
        if (_unsafe is { } problem)
            throw new RpcException(ErrorCodes.FeatureUnavailable, problem);
        _world = null;
    }
}
