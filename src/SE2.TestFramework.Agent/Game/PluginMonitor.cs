using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using HarmonyLib;
using Keen.VRage.Core.Plugins;
using SE2.TestFramework.Protocol;
using SE2Core;
using GameLogger = Keen.VRage.Library.Diagnostics.Log;
using LogSeverity = Keen.VRage.Library.Diagnostics.LogSeverity;

namespace SE2.TestFramework.Agent.Game;

/// <summary>
/// The other plugins in this process: whether each one loaded, its [TestRpc] methods, and everything
/// that goes to the logs or is thrown while it runs. Verified against 4.1.1.97 by decompile:
///   PluginHost loads "-plugins:a.dll;b.dll" in its constructor (Assembly.LoadFrom, first IPlugin type),
///   and a file that fails to load gives a message box that closes the game (PostEngineInit).
///   Started through Steam, that is the loader, which adds the agent and the others to the same PluginHost.
///   Log.AddLogWatcher only sees lines written with a severity. Exceptions and failed assertions go
///   through the plain Log.WriteLine(string), hence the postfix (Hooks.GameLog).
/// </summary>
internal static class PluginMonitor
{
    private const int MaxStackWalksPerSecond = 200;
    private const int MaxRepeats = 20;

    public static readonly LogBuffer Buffer = new();

    private static PluginHost? _host;
    private static volatile Assembly[] _underTest = [];
    private static List<PluginInfo> _plugins = new();
    private static GameLogger? _watched;

    [ThreadStatic] private static bool _inHandler;
    [ThreadStatic] private static WeakReference<Exception>? _lastSeen;
    private static readonly Dictionary<string, int> Repeats = new();
    private static long _walkSecond;
    private static int _walks;
    private static long _skipNoted = long.MinValue / 2;

    /// <summary>From the plugin constructor: only keeps the reference.</summary>
    public static void Attach(PluginHost host) => _host = host;

    public static List<PluginInfo> Plugins => _plugins;

    /// <summary>Pump thread, once, after the features are installed and before the RPC server starts.</summary>
    public static void Start(RpcServer rpc)
    {
        var infos = new List<PluginInfo>();
        var assemblies = new List<Assembly>();
        Assembly self = typeof(PluginMonitor).Assembly;
        foreach (string entry in StartInfo.Current.Plugins())
        {
            Assembly? asm = null;
            string? error = null;
            try
            {
                error = StartInfo.Current.PluginError(entry);
                asm = FindLoaded(entry) ?? (error == null ? TryLoadForReason(entry, out error) : null);
            }
            catch (Exception ex) { error = ex.Message; }
            // Plugins can't change after startup, so one look is enough.
            bool loaded = asm != null && _host!.Plugins.Any(p => p.GetType().Assembly == asm);
            if (!loaded)
                error ??= "The assembly has no non-abstract class that implements Keen.VRage.Core.Plugins.IPlugin.";

            var info = new PluginInfo
            {
                Path = entry,
                Name = asm?.GetName().Name ?? Path.GetFileNameWithoutExtension(entry),
                Version = asm?.GetName().Version?.ToString(),
                Loaded = loaded,
                Error = loaded ? null : error,
            };
            infos.Add(info);
            if (loaded && asm != self)
            {
                assemblies.Add(asm!);
                AddMethods(rpc, asm!, info);
            }
            Log.Write($"Plugin {info.Name}: {(loaded ? $"loaded, {info.Methods.Count} test methods" : $"NOT loaded - {error}")}");
            foreach (string problem in info.Problems)
                Log.Write($"  {problem}");
        }
        _plugins = infos;
        _underTest = assemblies.ToArray();

        CapturePluginLogs(assemblies.Append(self));
        AppDomain.CurrentDomain.FirstChanceException += OnFirstChance;
    }

    public static void Stop() => AppDomain.CurrentDomain.FirstChanceException -= OnFirstChance;

    // ---------------- which plugins ----------------

    private static Assembly? FindLoaded(string entry)
    {
        var loaded = AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic).ToArray();
        if (!entry.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            string name = Path.GetFileNameWithoutExtension(entry);
            return loaded.FirstOrDefault(a => a.GetName().Name == name);
        }
        string path = Path.GetFullPath(entry);
        var byPath = loaded.FirstOrDefault(a => a.Location.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (byPath != null || !File.Exists(path))
            return byPath;
        // LoadFrom returns an already loaded assembly with the same identity, whatever its folder.
        string identity = AssemblyName.GetAssemblyName(path).FullName;
        return loaded.FirstOrDefault(a => a.FullName == identity);
    }

    /// <summary>The game only logs why a load failed; doing the same call again gives the reason.</summary>
    private static Assembly? TryLoadForReason(string entry, out string? error)
    {
        error = null;
        try { return entry.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? Assembly.LoadFrom(entry) : Assembly.Load(entry); }
        catch (Exception ex)
        {
            error = $"{ex.GetType().Name}: {ex.Message}";
            return null;
        }
    }

    private static void AddMethods(RpcServer rpc, Assembly asm, PluginInfo info)
    {
        foreach (var f in ExtensionMethods.Discover(asm, rpc.IsRegistered, info.Problems))
        {
            rpc.Register(f.Name, ExtensionMethods.CreateHandler(f, Run));
            info.Methods.Add(f.Name);
        }
    }

    private static Task<object?> Run(ExtensionMethods.RunOn thread, Func<object?> call)
    {
        if (thread is ExtensionMethods.RunOn.ServerTick or ExtensionMethods.RunOn.ClientTick && !Sessions.WorldLoaded)
            throw new RpcException(ErrorCodes.NoWorldLoaded, "No world loaded. Load or create a world first (or give the method Thread = TestThread.Engine).");
        return thread switch
        {
            ExtensionMethods.RunOn.ServerTick => Dispatch.OnServerTick(call),
            ExtensionMethods.RunOn.ClientTick => Dispatch.OnClientTick(call),
            ExtensionMethods.RunOn.Engine => Dispatch.OnEngine(call),
            _ => Task.Run(call),
        };
    }

    // ---------------- game log ----------------

    /// <summary>Engine thread, every second: also follows the game if it replaces its log.</summary>
    public static void WatchGameLog()
    {
        if (!Hooks.GameLog.On || GameLogger.Default is not { } log || ReferenceEquals(log, _watched))
            return;
        log.AddLogWatcher(LogSeverity.Debug, OnSeverityLine);
        _watched = log;
    }

    /// <summary>Runs inside the game's log lock, on any thread: only queues.</summary>
    private static void OnSeverityLine(LogSeverity severity, string message, int lineNumber) =>
        Buffer.Add(LogSources.Game, severity.ToString(), message, severity >= LogSeverity.Error ? ErrorKinds.LogError : null);

    /// <summary>Postfix on Log.WriteLine(string).</summary>
    public static void OnPlainLine(GameLogger __instance, string msg)
    {
        // The game keeps separate Log objects for render, stats and so on; only the main one matters here.
        if (msg == null || !ReferenceEquals(__instance, GameLogger.Default))
            return;
        string? kind = LogBuffer.ClassifyPlainLine(msg);
        Buffer.Add(LogSources.Game, kind == null ? "Info" : "Error", msg, kind);
    }

    // ---------------- plugin logs ----------------

    /// <summary>
    /// Plugins made with Keen's PrototypeEngineers skill carry their own copy of SE2Core.Log and write to
    /// their own file. Copy those lines here too. Other plugins' private logs can't be seen.
    /// </summary>
    private static void CapturePluginLogs(IEnumerable<Assembly> assemblies)
    {
        var harmony = new Harmony("se2.testframework.agent.pluginlogs");
        foreach (var asm in assemblies)
        {
            try
            {
                var write = asm.GetType("SE2Core.Log")?.GetMethod("Write", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, [typeof(string)]);
                if (write != null)
                    harmony.Patch(write, postfix: new HarmonyMethod(typeof(PluginMonitor), nameof(OnPluginLog)));
            }
            catch (Exception ex) { Log.Write($"Can't follow the log of {asm.GetName().Name}: {ex.Message}"); }
        }
    }

    private static void OnPluginLog(MethodBase __originalMethod, string __0)
    {
        var asm = __originalMethod.DeclaringType!.Assembly;
        string source = asm == typeof(PluginMonitor).Assembly ? LogSources.Agent : LogSources.PluginPrefix + asm.GetName().Name;
        Buffer.Add(source, "Info", __0 ?? "");
    }

    // ---------------- exceptions thrown under a plugin ----------------

    /// <summary>
    /// Runs for every exception thrown in the process, on the throwing thread, before any catch. Must be
    /// cheap and must never throw. Most of the game's own exceptions stop at the rate limit or stack check.
    /// </summary>
    private static void OnFirstChance(object? sender, FirstChanceExceptionEventArgs e)
    {
        var plugins = _underTest;
        if (_inHandler || plugins.Length == 0 || e.Exception is OperationCanceledException or RpcException or OutOfMemoryException or InsufficientExecutionStackException)
            return;
        _inHandler = true;
        try
        {
            // A rethrow raises the event again for the same object.
            if (_lastSeen != null && _lastSeen.TryGetTarget(out var last) && ReferenceEquals(last, e.Exception))
                return;
            if (!TakeWalk())
            {
                NoteSkipped();
                return;
            }
            _lastSeen = new WeakReference<Exception>(e.Exception);

            var trace = new StackTrace(1, false);
            for (int i = 0; i < trace.FrameCount; i++)
            {
                var method = trace.GetFrame(i)?.GetMethod();
                if (method?.DeclaringType?.Assembly is not { } asm || Array.IndexOf(plugins, asm) < 0)
                    continue;
                string key = $"{e.Exception.GetType().FullName}|{asm.FullName}|{method.DeclaringType.FullName}.{method.Name}";
                int count;
                lock (Repeats)
                    Repeats[key] = count = Repeats.GetValueOrDefault(key) + 1;
                if (count <= MaxRepeats)
                    Buffer.Add(LogSources.PluginPrefix + asm.GetName().Name, "Error",
                        $"{e.Exception.GetType().FullName}: {e.Exception.Message}\n{trace}{(count == MaxRepeats ? "\n(more of these won't be reported)" : "")}",
                        ErrorKinds.Thrown);
                return;
            }
        }
        catch (Exception) { /* never break the thrower */ }
        finally { _inHandler = false; }
    }

    /// <summary>Too many exceptions at once to look at each: say so, or "nothing thrown" would be a guess.</summary>
    private static void NoteSkipped()
    {
        long now = Environment.TickCount64;
        long last = Interlocked.Read(ref _skipNoted);
        if (now - last < 10_000 || Interlocked.CompareExchange(ref _skipNoted, now, last) != last)
            return;
        Buffer.Add(LogSources.Agent, "Warning",
            $"More than {MaxStackWalksPerSecond} exceptions in a second; the rest were not checked for a tested plugin.", ErrorKinds.Thrown);
    }

    private static bool TakeWalk()
    {
        long second = Environment.TickCount64 / 1000;
        if (Interlocked.Exchange(ref _walkSecond, second) != second)
            Interlocked.Exchange(ref _walks, 0);
        return Interlocked.Increment(ref _walks) <= MaxStackWalksPerSecond;
    }
}
