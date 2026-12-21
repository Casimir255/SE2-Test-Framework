using System.Reflection;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.RuntimeSystems;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.VRage.Core;
using Keen.VRage.Core.Worlds;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Filesystem;
using Keen.VRage.Library.Filesystem.StorageManagers;
using Keen.VRage.Library.Utils;
using SE2.TestFramework.Protocol;
using SE2Core;
using AtomicFlag = Keen.VRage.Library.Threading.AtomicFlag;
using KeenTask = Keen.VRage.Library.Threading.Task;
using KeenTasks = Keen.VRage.Library.Threading.TaskExtensions;

namespace SE2.TestFramework.Agent.Game;

/// <summary>
/// Loading and unloading worlds the way the main menu does. Verified against 4.1.1.97 by decompile:
///   MainMenuComponent.LoadGame -> IGameApp.LoadGame(WorldLoadArgs) -> LoadGameAsync. GameAppComponent on the engine entity
///   implements it.
///   GameAppComponent._isTransitioning is set for as long as a load, join or disconnect runs; any other one started
///   meanwhile only throws. So while the agent's load runs, nothing else can open or leave a world.
///   LoadGameAsync prepares with the menu still up, then throws out whatever is open and makes the server entity, then the
///   client's. GameCoreScene.GameServer is null until the server entity is ready. The task ends when the world is loaded.
///   After an error too, but always as cancelled: the reason is only in the game log.
///   Disconnect goes to the menu. It is async void, so an exception in it would end the game: never call it in a transition.
/// Whose world it is: see <see cref="WorldOwnership"/>. The object is the server entity, a new one for each load.
///   Scenarios: MainMenuComponent.StartScenario loads the content world's ContainerId,
///   SaveHelper.GetContentSaveId(folder) ("$Content:&lt;folder&gt;"), as DefaultWorldsComponent registers them.
///   The exe's own -start:&lt;container id&gt; argument loads a save at startup (GameApp.TryGetWorldLoadArgsFromStartupArguments).
/// Autosave is turned off for worlds the agent loads, so a test run never writes to a save.
/// </summary>
internal static class Worlds
{
    private static volatile string _state = "menu";
    private static volatile string? _worldName;
    private static volatile IGameApp? _app;
    private static volatile GameCoreScene? _core;
    private static readonly WorldOwnership Own = new();
    private static int _busy; // 1 while a load or unload runs
    private static volatile bool _ownLoadRuns; // the game is busy with the agent's load
    private static FieldInfo? _transition;

    /// <summary>For the features that load and unload.</summary>
    public static void NeedTransitionFlag(Feature f) =>
        _transition = f.NeedField(typeof(Keen.Game2.GameAppComponentObjectBuilder).Assembly.GetType("Keen.Game2.GameAppComponent"), "_isTransitioning") ?? _transition;

    /// <summary>The core scene's thread: a load, join or disconnect is running.</summary>
    private static bool InTransition() => _transition?.GetValue(_app) is not AtomicFlag { IsSet: false };

    /// <summary>True from the moment the agent starts a load until that world is gone or the player's (Hooks.AutosavePrefix).</summary>
    public static bool SuppressAutosave => _ownLoadRuns || Own.IsOwnLoad(Current);

    /// <summary>The world the game has now, a new object for each load. Null while it loads. Any thread.</summary>
    private static object? Current => _core?.GameServer;

    public static WorldStateResult State()
    {
        bool loaded = Sessions.WorldLoaded;
        object? world = Current;
        bool own = loaded && Own.Owns(world, LoadedContainerId());
        return new()
        {
            State = loaded ? "loaded" : _state == "loading" || _state == "unloading" ? _state : "menu",
            WorldName = own ? _worldName : null,
            LoadedByAgent = own,
            WorldId = loaded && world != null ? Own.IdOf(world) : null,
            StartProblem = Problems.Text,
        };
    }

    private static readonly StartProblems Problems = new();

    /// <summary>
    /// Once, before the RPC server starts. After the loader the game goes to its menu, and the agent loads the world the run
    /// is for from there, as world.load does. Only when nothing can save it by itself.
    /// </summary>
    public static void FollowStart(StartInfo start)
    {
        if (start.Loader is not { } loader)
            return;
        LaunchRequest request = loader.Request;
        string? wanted = request.World ?? request.Scenario;
        Log.Write($"Started through the loader: {(wanted == null ? "no world" : $"world '{wanted}'")}.");
        if (StartCheck.Problem(loader) is { } problem)
        {
            Problems.NotSafe(problem);
            Log.Write(Problems.Text!);
            return;
        }
        if (wanted == null)
            return;
        _state = "loading";
        _ = Task.Run(() => LoadStartWorldAsync(wanted, isSave: request.World != null));
    }

    private static async Task LoadStartWorldAsync(string wanted, bool isSave)
    {
        try
        {
            var feature = isSave ? Hooks.WorldLoad : Hooks.WorldCreate;
            if (!feature.On)
                throw new RpcException(ErrorCodes.FeatureUnavailable, $"'{feature.Name}' is OFF in this game build: {feature.OffReason}");
            await WaitForMenuAsync();
            WorldListResult all = List();
            WorldInfo world = SaveScanner.Find(isSave ? all.Saves : all.Scenarios, wanted)
                ?? throw new RpcException(ErrorCodes.NotFound, $"There is no {(isSave ? "save" : "scenario")} '{wanted}'. See world.list.");
            await LoadAsync(world);
        }
        catch (Exception ex)
        {
            Problems.NotLoaded(ex.Message);
            Log.Write(Problems.Text!);
            // A load somebody else started meanwhile has its own state.
            if (Volatile.Read(ref _busy) == 0)
                _state = Sessions.WorldLoaded ? "loaded" : "menu";
        }
    }

    /// <summary>Throws unless the open world is this one, and the agent's. Any thread, right before the work.</summary>
    public static void Demand(string worldId)
    {
        if (Own.Refusal(worldId, Current, LoadedContainerId()) is { } refusal)
            throw refusal;
    }

    // Engine thread only.
    private static bool _sawWorld;
    private static bool _sawMenu;
    private static bool _checkBootWorld;

    /// <summary>Hooks.Tick saw a world come up.</summary>
    public static void OnWorldLoaded()
    {
        // The game goes straight into the world it was started into. After the menu, it is one somebody picked there.
        _checkBootWorld = !_sawWorld && !_sawMenu;
        _sawWorld = true;
    }

    /// <summary>
    /// Every Hooks.Tick. The world a "se2test launch --scenario/--world" run was started into counts as the agent's, so
    /// world.unload doesn't need force. If that one never loaded, the first world is one the player opened. Verified
    /// against 4.1.1.97 by decompile: WorldSessionComponent.SaveContainerId on the server entity is what the world was
    /// loaded from. It is set at the end of the load, which can be after the session shows up.
    /// </summary>
    public static void CheckBootWorld()
    {
        FindApp();
        _sawMenu |= _core?.MainMenu != null;
        // Notices when the player saved the agent's world as one of their own, so that it autosaves again.
        if (Own.IsOwnLoad(Current))
            Own.Owns(Current, LoadedContainerId());
        if (!_checkBootWorld || !Sessions.WorldLoaded || Current is not { } world || LoadedContainerId() is not { } id)
            return;
        _checkBootWorld = false;
        bool boot = StartInfo.Current.IsBootWorld(id);
        Log.Write($"First world: {id}, {(boot ? "the one the game was started into" : "not the one the game was started into")}.");
        if (boot)
            Own.Claim(world, id);
    }

    /// <summary>Engine thread. Null while the game starts.</summary>
    private static GameCoreScene? FindApp()
    {
        var core = Singleton<VRageCore>.Instance.Engine?.Scene?.UserObject as GameCoreScene;
        _core = core ?? _core;
        _app = core?.Engine?.SingleOrDefault<IGameApp>() ?? _app;
        return core;
    }

    /// <summary>What the world was loaded from, or null when the game doesn't say (yet). Any thread: only reads references.</summary>
    private static string? LoadedContainerId()
    {
        try
        {
            return _core?.GameServer?.TryGet<WorldSessionComponent>()?.SaveContainerId?.ToString();
        }
        catch (Exception ex)
        {
            if (_idProblem != ex.Message)
                Log.Write($"Can't tell which world this is, so it counts as the player's own: {ex.Message}");
            _idProblem = ex.Message;
            return null;
        }
    }

    private static volatile string? _idProblem;

    /// <summary>Hooks.Tick saw the world go away: the player quit or opened another one, or our unload.</summary>
    public static void OnWorldUnloaded()
    {
        _checkBootWorld = false;
        if (!SuppressAutosave)
            Own.Release();
    }

    public static WorldListResult List() => new()
    {
        Saves = SaveScanner.ListSaves(SaveScanner.DefaultSavesDir),
        Scenarios = SaveScanner.ListScenarios(SaveScanner.DefaultScenariosDir(AppContext.BaseDirectory)),
    };

    /// <summary><paramref name="mods"/> replaces the world's own mod list; null keeps it. Call <see cref="WaitForMenuAsync"/> first.</summary>
    public static async Task<WorldStateResult> LoadAsync(WorldInfo world, ModList? mods = null)
    {
        Problems.BeforeLoad();
        if (Sessions.WorldLoaded)
            throw new RpcException(ErrorCodes.InvalidParams, "A world is already loaded: call world.unload first.");
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            throw new RpcException(ErrorCodes.InvalidParams, "A world load or unload is already running.");

        _state = "loading";
        _worldName = world.Name;
        bool done = false;
        var ended = NewTask<bool>();
        try
        {
            long mark = PluginMonitor.Buffer.Mark;
            var started = NewTask<object>();
            string container = await Dispatch.OnEngine(() =>
            {
                ContainerId id = world.Kind == "scenario" ? SaveHelper.GetContentSaveId(world.Key) : new ContainerId(world.Key);
                Log.Write($"world.load: {world.Kind} '{world.Name}' ({id}), autosave off{(mods == null ? "" : $", mods: {string.Join(", ", mods.Records.Select(r => r.DisplayName))}")}");
                // The agent answers the game's questions about old and debug saves with yes, as -start: does.
                var args = new WorldLoadArgs { SaveId = id, EnableAutosave = false, OverrideModList = mods, SkipNewerSaveWarning = true, SkipDebugMenuWarning = true };
                KeenTasks.SkipWait(LoadKeen(Core(), args, id.ToString(), started, ended));
                return id.ToString();
            });
            await StartedAsync(started, "loading");

            // Sessions refresh at 1 Hz on the engine thread; a load takes tens of seconds.
            DateTime? up = null;
            done = await WorldLoading.UntilAsync(async () =>
            {
                // Until its task ends the game can only be busy with this load, also while the menu is still up.
                bool running = !ended.Task.IsCompleted;
                string? error = !ended.Task.IsFaulted ? null
                    : WorldLoading.ErrorIn(PluginMonitor.Buffer.Read(new LogReadParams { Since = mark, Limit = int.MaxValue }).Entries)
                        ?? WorldLoading.Short(ended.Task.Exception!.GetBaseException().Message);
                return await Dispatch.OnEngine(() =>
                {
                    bool same = Own.IsOwnLoad(Current);
                    if (!running && same && Sessions.WorldLoaded && ReferenceEquals(Sessions.World, Current))
                        up ??= DateTime.UtcNow;
                    return WorldLoading.IsDone(new WorldLoadLook
                    {
                        Own = running || same || Current == null,
                        AtMenu = !running && AtMenu(),
                        Up = DateTime.UtcNow - up,
                        Container = LoadedContainerId(),
                        Error = error,
                    }, world.Name, container);
                });
            }, TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(1));
            return done ? State() : throw new RpcException(ErrorCodes.EngineTimeout, "World load did not finish in 5 min (check the game window).");
        }
        finally
        {
            // Whatever else is open after a failed load counts as the player's: it is left alone, and saves as usual.
            // Only what the agent's own load left half done, or is still busy with, must not save.
            if (!done && ended.Task.IsCompletedSuccessfully)
                Own.Release();
            _state = Sessions.WorldLoaded ? "loaded" : "menu";
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    private static TaskCompletionSource<T> NewTask<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Looks and loads in one go on the core scene's thread: loading throws out whatever is open. The first world entity that
    /// is made while it runs is this load's server.
    /// </summary>
    private static async KeenTask LoadKeen(GameCoreScene core, WorldLoadArgs args, string container, TaskCompletionSource<object> started, TaskCompletionSource<bool> ended)
    {
        try
        {
            await KeenTask.SetLifetime(Singleton<FileSystem>.Instance.Lifetime);
            await core.Scene.MoveToDCS();
            if (started.Task.IsCompleted)
                return; // given up on
            if (!AtMenu() || InTransition())
                throw new RpcException(ErrorCodes.InvalidParams, "The game is not in its main menu: a world is open, or an error dialog waits for a click. Nothing was loaded.");
            Own.Release();
            bool claimed = false;
            Action<Entity> onAdded = e =>
            {
                try
                {
                    if (claimed || e.TryGet<WorldSessionComponent>() == null)
                        return;
                    claimed = true;
                    Own.Claim(e, container);
                }
                catch (Exception ex) { Log.Write($"world.load: can't tell which world is the agent's: {ex.Message}"); }
            };
            core.OnEntityAdded.Add(onAdded);
            _ownLoadRuns = true;
            try
            {
                KeenTask loading = _app!.LoadGameAsync(args);
                started.TrySetResult(core);
                await loading;
                ended.TrySetResult(true);
            }
            finally
            {
                _ownLoadRuns = false;
                core.OnEntityAdded.Remove(onAdded);
            }
        }
        catch (Exception ex)
        {
            if (!started.TrySetException(ex))
                ended.TrySetException(ex);
            _ = ended.Task.Exception; // Nobody may be waiting any more.
        }
    }

    /// <summary>Once this gave up, the step does nothing any more.</summary>
    private static async Task<object> StartedAsync(TaskCompletionSource<object> started, string what)
    {
        try { return await started.Task.WaitAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false); }
        catch (TimeoutException) when (started.TrySetCanceled())
        {
            throw new RpcException(ErrorCodes.EngineTimeout, $"The game did not start {what} in 30s (check the game window).");
        }
        catch (TimeoutException) { return await started.Task.ConfigureAwait(false); }
    }

    /// <summary>
    /// The agent answers before the game has opened its menu. A world loaded then would be thrown out again by the menu,
    /// and the game doesn't know its mods yet.
    /// </summary>
    public static async Task WaitForMenuAsync()
    {
        if (_menuReady || Sessions.WorldLoaded)
            return;
        bool menu = await WorldLoading.UntilAsync(async () => Sessions.WorldLoaded || await Dispatch.OnEngine(() => _sawWorld || AtMenu()),
            TimeSpan.FromMinutes(2), TimeSpan.FromMilliseconds(500));
        if (!menu)
            throw new RpcException(ErrorCodes.EngineTimeout, "The game's main menu did not open in 2 min (check the game window).");
        // The menu is there before its scene has finished loading.
        await Task.Delay(5000).ConfigureAwait(false);
        _menuReady = true;
    }

    private static volatile bool _menuReady;

    /// <summary>Engine thread.</summary>
    private static GameCoreScene Core() =>
        FindApp() is { } core && _app != null ? core : throw new RpcException(ErrorCodes.InternalError, "The game's core scene is not up yet.");

    /// <summary>Engine thread or the core scene's: nothing loaded or loading, main menu up.</summary>
    private static bool AtMenu()
    {
        FindApp();
        return _core is { MainMenu: not null, GameServer: null, GameClient: null };
    }

    /// <summary>To the main menu without saving. Without <paramref name="force"/> only from the agent's own world.</summary>
    public static async Task<WorldStateResult> UnloadAsync(bool force)
    {
        if (!Sessions.WorldLoaded)
            return State();
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            throw new RpcException(ErrorCodes.InvalidParams, "A world load or unload is already running.");
        _state = "unloading";
        try
        {
            string? expected = ExpectedWorld.Id;
            var left = NewTask<object>();
            await Dispatch.OnEngine(() =>
            {
                KeenTasks.SkipWait(UnloadKeen(Core(), force, expected, left));
                return true;
            });
            object old = await StartedAsync(left, "to unload the world");
            if (!await WorldLoading.UntilAsync(() => Task.FromResult(!Sessions.WorldLoaded || !ReferenceEquals(Sessions.World, old)), TimeSpan.FromMinutes(2), TimeSpan.FromMilliseconds(500)))
                throw new RpcException(ErrorCodes.EngineTimeout, "World unload did not finish in 2 min (check the game window).");
            _state = "menu"; // before State(), or the reply still says "unloading"
            return State();
        }
        finally
        {
            _state = Sessions.WorldLoaded ? "loaded" : "menu";
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    /// <summary>Looks whose world it is and leaves it in one go on the core scene's thread, so it can't become another one in between.</summary>
    private static async KeenTask UnloadKeen(GameCoreScene core, bool force, string? expected, TaskCompletionSource<object> left)
    {
        try
        {
            await KeenTask.SetLifetime(Singleton<FileSystem>.Instance.Lifetime);
            await core.Scene.MoveToDCS();
            if (left.Task.IsCompleted)
                return; // given up on
            if (expected != null)
                Demand(expected);
            object? world = Current;
            if (!force && !Own.Owns(world, LoadedContainerId()))
                throw new RpcException(ErrorCodes.InvalidParams,
                    "This world was not loaded by the agent (it is the player's own). Unloading does not save, so unsaved progress would be lost; pass force to do it anyway.");
            if (InTransition())
                throw new RpcException(ErrorCodes.InvalidParams, "The game is already loading or leaving a world. Nothing was done.");
            Log.Write("world.unload: returning to the main menu (no save)");
            _app!.Disconnect();
            left.TrySetResult(world ?? left);
        }
        catch (Exception ex) { left.TrySetException(ex); }
    }
}
