using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Utils;
using Keen.VRage.Multiplayer.Replications.InProcess;
using SE2Core;

namespace SE2.TestFramework.Agent.Game;

/// <summary>
/// Used instead of SE2Core\Sessions.cs: it also knows which load of a world this is, and is safe to read from any thread.
/// Verified against 4.1.1.97 by decompile:
///   GameCoreScene.GameServer / GameClient : Entity?   (both set in single player, new ones for each load)
///   their WorldSessionComponent.OwnedSession
///   IInProcessReplicationPairingProvider (one per session) leads from an entity to the other session's copy of it.
/// Call <see cref="Refresh"/> on the engine thread; the properties may be read from any thread.
/// </summary>
internal static class Sessions
{
    private static volatile Session? _client;
    private static volatile Session? _server;
    private static volatile object? _world;

    public static Session? Client => _client;
    public static Session? Server => _server;
    public static bool WorldLoaded => _client != null && _server != null;
    /// <summary>What <see cref="Worlds.Current"/> was at the last refresh: another object means another load.</summary>
    public static object? World => _world;

    public static void Refresh()
    {
        Session? client = null, server = null;
        object? world = null;
        if (Singleton<VRageCore>.Instance.Engine?.Scene?.UserObject is GameCoreScene core)
        {
            Entity? serverGame = core.GameServer;
            world = serverGame;
            client = core.GameClient?.TryGet<WorldSessionComponent>()?.OwnedSession;
            server = serverGame?.TryGet<WorldSessionComponent>()?.OwnedSession;
        }

        if (!ReferenceEquals(client, _client))
            Log.Write(client != null ? "Client session attached." : "Client session gone.");
        if (!ReferenceEquals(server, _server))
            Log.Write(server != null ? "Server session attached." : "No server session (menu, or joined someone else's game).");
        _client = client;
        _server = server;
        _world = world;
    }

    /// <summary>Client tick: the client's copy of a server entity, or null when it has none (yet).</summary>
    public static Entity? ClientCopy(Entity entity)
    {
        try { return _server?.TryGet<IInProcessReplicationPairingProvider>()?.GetPairedObject(entity); }
        catch (Exception) { return null; } // the game throws when there is none
    }

    public static void Clear()
    {
        _client = null;
        _server = null;
        _world = null;
    }
}
