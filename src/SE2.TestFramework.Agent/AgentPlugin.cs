using Keen.VRage.Core;
using Keen.VRage.Core.Plugins;
using Keen.VRage.Library.Utils;
using SE2.TestFramework.Agent.Game;
using SE2.TestFramework.Protocol;
using SE2Core;

namespace SE2.TestFramework.Agent;

/// <summary>
/// SE2 Test Framework agent: an in-game plugin that lets tests and tools drive a running client
/// over localhost JSON-RPC (POST http://127.0.0.1:27080/rpc with a bearer token). It writes
/// {port, token, pid, gameVersion} to %LOCALAPPDATA%\se2-test-framework\agent.json once the engine
/// is up; the se2test CLI and SE2.TestFramework.Client read that file.
///
/// Layout (keeps game updates cheap):
///   Game\      the ONLY code that touches the game: features, hooks, sessions, the RPC methods.
///   *.cs       plain .NET (the RPC server). No Keen.* namespaces except math.
///   SE2Core\   shared core, vendored from the PrototypeEngineers skill. Don't edit.
///
/// Load: SpaceEngineers2.exe "-plugins:C:\path\to\SE2.TestFramework.Agent.dll", or through the loader plugin
///       (SE2.TestFramework.Loader) when the game is started from Steam.
/// Log:  %APPDATA%\SpaceEngineers2\TestAgent\TestAgent*.log
/// </summary>
public class AgentPlugin : IPlugin, IDisposable
{
    private readonly Timer _timer;
    private bool _installed;
    private bool _serving;
    private volatile bool _ticked;
    private int _tickQueued;
    private volatile bool _disposed;
    private RpcServer? _rpc;

    public AgentPlugin(PluginHost host)
    {
        // Keep the constructor tiny. The game relaunches itself once at startup, so this runs in
        // a bootstrapper process too, long before the engine exists. Never patch, bind ports or
        // touch game types here.
        Log.Init("TestAgent");
        Log.Write("Plugin loaded.");
        PluginMonitor.Attach(host);
        _timer = new Timer(_ => Pump(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1));
    }

    private void Pump()
    {
        try
        {
            if (!_disposed && VRageCore.HasValue)
            {
                if (!_installed)
                {
                    _installed = true;
                    try { Feature.InstallAll(new HarmonyLib.Harmony("se2.testframework.agent")); }
                    catch (Exception ex) { Log.Write($"Install failed: {ex}"); }
                }
                // The copy that hands over to Steam brings up the engine too, but quits before its main loop runs.
                // Nobody may take it for the game.
                if (_ticked && !_serving)
                {
                    _serving = true;
                    StartRpc();
                }

                if (Interlocked.CompareExchange(ref _tickQueued, 1, 0) == 0)
                {
                    Singleton<VRageCore>.Instance.UpdateQueue.Enqueue(() =>
                    {
                        Interlocked.Exchange(ref _tickQueued, 0);
                        if (_disposed)
                            return;
                        _ticked = true;
                        try { Hooks.Tick(); }
                        catch (Exception ex) { Log.Write($"Tick failed: {ex.Message}"); }
                    });
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Pump error: {ex.Message}");
        }
        Log.Flush();
    }

    /// <summary>
    /// Starts the listener once per game process. It stays up in the main menu too, so clients can
    /// ping and see "no world loaded"; world-bound methods answer NoWorldLoaded until a world loads.
    /// </summary>
    private void StartRpc()
    {
        try
        {
            var rpc = new RpcServer { Log = Log.Write, CheckWorld = _ => Dispatch.OnEngine(() => true) };
            AgentMethods.Register(rpc);
            try { PluginMonitor.Start(rpc); }
            catch (Exception ex) { Log.Write($"Plugin check failed: {ex}"); }
            // Before anyone can ask for the world.
            Worlds.FollowStart(StartInfo.Current);
            rpc.Start();
            _rpc = rpc;
            EndpointFile.Write(new EndpointInfo
            {
                Port = rpc.Port,
                Token = rpc.Token,
                Pid = Environment.ProcessId,
                GameVersion = GameVersion.Running?.ToString() ?? "unknown",
                AgentVersion = AgentMethods.AgentVersion,
                StartedAt = DateTimeOffset.Now,
            });
            Log.Write($"RPC listening on http://127.0.0.1:{rpc.Port}{ProtocolInfo.RpcPath}; endpoint file {EndpointFile.DefaultPath}");
        }
        catch (Exception ex)
        {
            Log.Write($"RPC start failed: {ex}");
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Dispose();
        PluginMonitor.Stop();
        try
        {
            _rpc?.Dispose();
            _rpc = null;
            EndpointFile.DeleteIfOwned(Environment.ProcessId);
            Dispatch.FailPendingSceneWork();
            Sessions.Clear();
        }
        catch (Exception ex) { Log.Write($"Dispose: {ex.Message}"); }
        Log.Close();
    }
}
