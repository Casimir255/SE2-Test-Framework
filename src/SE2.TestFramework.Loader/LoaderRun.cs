using System.Reflection;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Loader;

/// <summary>What the loader does to the game. The tests have their own.</summary>
public interface ILoaderGame
{
    /// <summary>Gets ready to apply the request's settings when the engine is built. Throws if this game build can't.</summary>
    void Prepare(LaunchRequest request, Action<string> problem);
    /// <summary>Takes that back.</summary>
    void Cancel();
    /// <summary>Loads a plugin the way the game does for its -plugins: argument. Throws with the reason if that fails.</summary>
    void AddPlugin(string dll);
    /// <summary>
    /// The same for an entry of the command line. For a file that doesn't load, the game then shows its message box, as for
    /// one of its own. Throws what the plugin throws.
    /// </summary>
    void AddFromArgument(string entry);
}

/// <summary>
/// Adds the plugins of further -plugins: arguments, and follows one waiting request (plain .NET, linked into the tests).
/// Without either it does nothing at all.
/// </summary>
public static class LoaderRun
{
    public const string SteamAppId = "1133870";
    private const string PluginsArg = "-plugins:";

    /// <summary>Never throws.</summary>
    public static void Start(LaunchFiles files, ILoaderGame game, string[] args, Func<string, string?> environment, Func<DateTimeOffset> now)
    {
        try { AddOtherArguments(files, game, args, now); }
        catch (Exception) { /* as below */ }
        try
        {
            if (!File.Exists(files.Request))
                return;
            // The copy the game starts to send a crash report.
            if (environment("RestartToReport") == "1")
                return;
            var log = new LoaderLog(files, now);
            // SteamAPI_RestartAppIfNecessary makes a copy without this exit after a few seconds, and has Steam start another one.
            if (environment("SteamAppId") != SteamAppId)
            {
                const string message = "Steam did not start this copy of the game, so the request is left for the one that Steam starts.";
                if (files.FolderProblem() == null && LaunchFile.PeekNonce(files.Request) is { } waiting)
                    Answer(files, log, waiting, LaunchStates.Waiting, message);
                return;
            }
            var (request, nonce, problem) = LaunchRequest.Claim(files, now);
            if (request == null)
            {
                if (problem != null)
                    Answer(files, log, nonce, LaunchStates.Refused, problem);
                return;
            }
            Follow(files, log, game, request);
        }
        catch (Exception) { /* the game must start whatever happens here */ }
    }

    /// <summary>
    /// The game only reads its first -plugins: argument (PluginHost.LoadPluginsFromArgs). With the loader's line in Steam that
    /// can be the loader's, and the one of 'se2test launch --direct' comes second.
    /// </summary>
    private static void AddOtherArguments(LaunchFiles files, ILoaderGame game, string[] args, Func<DateTimeOffset> now)
    {
        var all = args.Where(a => a.StartsWith(PluginsArg, StringComparison.Ordinal))
            .Select(a => a[PluginsArg.Length..].Split(';', StringSplitOptions.RemoveEmptyEntries)).ToList();
        if (all.Count < 2)
            return;
        // The game adds those of the first itself. This loader is being made right now: adding it again would never end.
        var known = new HashSet<string>(all[0], StringComparer.OrdinalIgnoreCase);
        var errors = new Dictionary<string, string>();
        foreach (string entry in all.Skip(1).SelectMany(e => e))
        {
            if (!known.Add(entry) || Path.GetFileName(entry).Equals(LaunchFiles.LoaderName, StringComparison.OrdinalIgnoreCase))
                continue;
            try { game.AddFromArgument(entry); }
            catch (Exception ex)
            {
                errors[entry] = Reason(ex);
                new LoaderLog(files, now).Write($"plugin not loaded: {entry}: {Reason(ex)}");
            }
        }
        if (errors.Count > 0)
            LoaderStart.PublishArgumentErrors(errors);
    }

    private static void Follow(LaunchFiles files, LoaderLog log, ILoaderGame game, LaunchRequest request)
    {
        var start = new LoaderStart { Request = request };
        // The settings first: without them nothing may be loaded.
        try { game.Prepare(request, Late); }
        catch (Exception ex)
        {
            Undo();
            Answer(files, log, request.Nonce, LaunchStates.Refused, $"This game build doesn't take the settings of a test run ({Reason(ex)}). Start with --direct.");
            return;
        }
        start.Publish();
        try { game.AddPlugin(request.Agent); }
        catch (Exception ex)
        {
            Undo();
            Answer(files, log, request.Nonce, LaunchStates.Refused, $"The agent {request.Agent} did not load: {Reason(ex)}");
            return;
        }
        foreach (string plugin in request.Plugins)
        {
            try { game.AddPlugin(plugin); }
            catch (Exception ex)
            {
                // The agent reports it, as for a plugin the game could not load.
                start.PluginErrors[plugin] = Reason(ex);
                log.Write($"plugin not loaded: {plugin}: {Reason(ex)}");
            }
        }
        start.Publish();
        Answer(files, log, request.Nonce, LaunchStates.Accepted, null);

        void Undo()
        {
            try { game.Cancel(); }
            catch (Exception) { }
            LoaderStart.Clear();
        }

        // The engine is built after all plugins are loaded, so this comes last.
        void Late(string problem)
        {
            start = start with { Problem = problem };
            start.Publish();
            log.Write(problem);
        }
    }

    private static void Answer(LaunchFiles files, LoaderLog log, string? nonce, string state, string? message)
    {
        log.Write(message == null ? state : $"{state}: {message}");
        if (nonce == null)
            return;
        try { new LaunchResult { Nonce = nonce, State = state, Message = message, Pid = Environment.ProcessId }.Write(files); }
        catch (Exception ex) { log.Write($"can't answer: {ex.Message}"); }
    }

    private static string Reason(Exception ex)
    {
        while (ex is TargetInvocationException or TypeInitializationException && ex.InnerException != null)
            ex = ex.InnerException;
        return $"{ex.GetType().Name}: {ex.Message}";
    }
}

/// <summary>One line for each request, in the loader's own folder. Never throws.</summary>
public sealed class LoaderLog(LaunchFiles files, Func<DateTimeOffset> now)
{
    private const int MaxBytes = 100_000;

    public void Write(string text)
    {
        try
        {
            if (!Directory.Exists(files.LoaderFolder))
                return;
            var file = new FileInfo(files.LoaderLog);
            if (file.Exists && file.Length > MaxBytes)
                File.WriteAllLines(file.FullName, File.ReadAllLines(file.FullName).TakeLast(100));
            string line = text.ReplaceLineEndings(" ");
            File.AppendAllText(file.FullName, $"{now().UtcDateTime:yyyy-MM-dd HH:mm:ss}Z pid {Environment.ProcessId} {line}{Environment.NewLine}");
        }
        catch (Exception) { }
    }
}
