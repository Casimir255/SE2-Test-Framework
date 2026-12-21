using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Simulation.GameSystems.Control;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.Player;
using Keen.Game2.Simulation.Utils;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Shared;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Agent.Game;

/// <summary>
/// Reads and resolves entities. Server* members run on the SERVER scene thread (Dispatch.OnServerTick);
/// Client* members on the CLIENT scene thread. Verified against 4.1.1.97 by decompile:
///   ClientPlayersSessionComponent.LocalPlayerIdentity / LocalPlayerController, PlayerCharacterData.PlayerName
///   ControlPerPlayerData.LastControlledEntity via session.Get&lt;IPerPlayerData&gt;(); the player's client stores it there
///   PlayerCharacterNameProviderComponent.DisplayName, SeatableComponent.CurrentSeat (ISeat.Entity/Parent)
///   CubeGridComponent.DisplayName, RigidBodyData.LinearVelocity, EntityParentData.ParentEntity
/// </summary>
internal static class World
{
    // ---------------- client snapshot (client tick) ----------------

    /// <summary>What the client knows about the local player, refreshed from the client tick.</summary>
    internal sealed record ClientPlayer(IdentityId Identity, string? Name, Vector3D? Position);

    private static volatile ClientPlayer? _clientPlayer;
    public static ClientPlayer? LocalPlayer => _clientPlayer;

    /// <summary>Client scene thread. Cheap; called every ~30 client ticks.</summary>
    public static void RefreshClientPlayer()
    {
        var client = Sessions.Client;
        var players = client?.SessionComponents.TryGet<ClientPlayersSessionComponent>();
        if (players == null)
        {
            _clientPlayer = null;
            return;
        }
        IdentityId id = players.LocalPlayerIdentity;
        string? name = null;
        try
        {
            if (client!.TryGet<IPerPlayerDataClient>() is not { IsReplicated: false })
                name = client!.Get<IPerPlayerData>().GetPerPlayerData<PlayerCharacterData>(id).PlayerName;
        }
        catch (Exception) { /* not replicated yet */ }
        Vector3D? pos = null;
        var entity = players.LocalPlayerController?.GetBottomControllable()?.Entity;
        if (entity != null && entity.Data.TryGet<WorldTransform>(out var wt))
            pos = wt.Position;
        _clientPlayer = new ClientPlayer(id, string.IsNullOrEmpty(name) ? null : name, pos);
    }

    public static void ClearClientPlayer() => _clientPlayer = null;

    // ---------------- server resolution ----------------

    /// <summary>Server thread. The local player's character on the server, or null.</summary>
    public static Entity? ServerLocalCharacter(Session server)
    {
        var cp = _clientPlayer;
        // 1. The identity's last controlled entity.
        if (cp != null)
        {
            try
            {
                var last = server.Get<IPerPlayerData>().GetPerPlayerData<ControlPerPlayerData>(cp.Identity).LastControlledEntity;
                if (last != null && IsCharacter(last) && World.InScene(server, last))
                    return last;
            }
            catch (Exception) { /* identity not known on the server: fall through */ }
        }
        // 2. Single player has one player character; if several, the one nearest the client's view of us.
        Entity? best = null;
        double bestDist = double.MaxValue;
        foreach (Entity e in server.Entities)
        {
            if (!IsCharacter(e) || !e.Data.TryGet<WorldTransform>(out var wt))
                continue;
            double d = cp?.Position is { } p ? Distance(wt.Position, p) : 0;
            if (d < bestDist)
            {
                best = e;
                bestDist = d;
            }
        }
        return best;
    }

    /// <summary>Server thread. Resolves a selector to one entity, or null.</summary>
    public static Entity? Resolve(Session server, EntitySelector selector)
    {
        switch (selector.Kind)
        {
            case SelectorKind.LocalPlayer:
                return ServerLocalCharacter(server);
            case SelectorKind.Id:
                foreach (Entity e in server.Entities)
                    if (e.DEntity.ToString() == selector.Value)
                        return e;
                return null;
            default:
                // Grids first (exact, case-insensitive), then player characters by player name.
                Entity? character = null;
                foreach (Entity e in server.Entities)
                {
                    if (e.Data.Has<EntityParentData>())
                        continue;
                    string? name = NameOf(e);
                    if (!PlainText.SameName(name, selector.Value))
                        continue;
                    if (IsGrid(e))
                        return e;
                    character ??= e;
                }
                return character;
        }
    }

    public static Entity ResolveOrThrow(Session server, string selectorText)
    {
        EntitySelector sel;
        try { sel = EntitySelector.Parse(selectorText); }
        catch (FormatException ex) { throw new RpcException(ErrorCodes.InvalidParams, ex.Message); }
        return Resolve(server, sel) ?? throw new RpcException(ErrorCodes.NotFound, $"No entity matches {sel}.");
    }

    // ---------------- describing entities ----------------

    public static bool IsCharacter(Entity e) => Find<CharacterComponent>(e) != null;
    public static bool IsGrid(Entity e) => Find<CubeGridComponent>(e) != null;

    /// <summary>Grid name or player name, else null.</summary>
    public static string? NameOf(Entity e)
    {
        try
        {
            if (Find<CubeGridComponent>(e) is { } grid)
                return grid.DisplayName.ToString().Plain();
            if (Find<PlayerCharacterNameProviderComponent>(e) is { } player)
            {
                string n = player.DisplayName.ToString();
                return string.IsNullOrEmpty(n) ? null : n;
            }
        }
        catch (Exception) { /* name not available on this copy */ }
        return null;
    }

    /// <summary>
    /// Session.IsEntityInScene throws for an entity that was destroyed in the meantime, for example a grid without blocks. Call it on the session's tick.
    /// </summary>
    public static bool InScene(Session session, Entity e) => e.Scene is { } scene && scene.IsEntityAlive(e.DEntity) && session.IsEntityInScene(e);

    /// <summary>
    /// Component lookup by scanning (entity.TryGet&lt;T&gt; throws for types without a default tag -
    /// cookbook 4.0 note), first match.
    /// </summary>
    public static T? Find<T>(Entity e) where T : class
    {
        foreach (var c in e.Components)
            if (c is T t)
                return t;
        return null;
    }

    public static Vector3D? Velocity(Entity e) =>
        e.Data.TryGet<RigidBodyData>(out var rb) ? new Vector3D(rb.LinearVelocity.X, rb.LinearVelocity.Y, rb.LinearVelocity.Z) : null;

    /// <summary>The top-level grid an entity (block, seat) belongs to, walking EntityParentData.</summary>
    public static Entity? GridOf(Session session, Entity e)
    {
        Entity? current = e;
        for (int depth = 0; current != null && depth < 16; depth++)
        {
            if (IsGrid(current) && !current.Data.Has<EntityParentData>())
                return current;
            if (!current.Data.TryGet<EntityParentData>(out var parent))
                return IsGrid(current) ? current : null;
            current = FindByDEntity(session, parent.ParentEntity);
        }
        return null;
    }

    private static Entity? FindByDEntity(Session session, DEntity id)
    {
        foreach (Entity e in session.Entities)
            if (e.DEntity == id)
                return e;
        return null;
    }

    public static EntityInfo Describe(Entity e, bool full, bool includeComponents, Vector3D? near = null)
    {
        string[] comps = AgentMethods.ComponentNames(e);
        e.Data.TryGet<WorldTransform>(out var wt);
        double? distance = near is { } n ? Distance(wt.Position, n) : null;
        return new EntityInfo
        {
            Id = e.DEntity.ToString(),
            TypeName = AgentMethods.Classify(comps),
            DisplayName = NameOf(e),
            Position = ToVec3(wt.Position),
            Distance = distance,
            Orientation = full ? new Quat(wt.Orientation.X, wt.Orientation.Y, wt.Orientation.Z, wt.Orientation.W) : null,
            Velocity = full && Velocity(e) is { } v ? ToVec3(v) : null,
            Components = includeComponents ? comps : null,
        };
    }

    // ---------------- player.get (server thread) ----------------

    public static PlayerInfo DescribePlayer(Session server)
    {
        var character = ServerLocalCharacter(server);
        if (character == null)
            return new PlayerInfo { Name = _clientPlayer?.Name };

        EntityInfo? seatInfo = null, gridInfo = null;
        if (Find<SeatableComponent>(character)?.CurrentSeat is { } seat)
        {
            seatInfo = Describe(seat.Entity, full: true, includeComponents: false);
            Entity? grid = GridOf(server, seat.Entity) ?? (seat.Parent is { } p ? GridOf(server, p) : null);
            if (grid != null)
                gridInfo = Describe(grid, full: true, includeComponents: false);
        }

        return new PlayerInfo
        {
            Name = NameOf(character) ?? _clientPlayer?.Name,
            Character = Describe(character, full: true, includeComponents: false),
            Controlled = seatInfo,
            Seated = seatInfo != null,
            SeatGrid = gridInfo,
        };
    }

    public static double Distance(Vector3D a, Vector3D b)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    public static Vec3 ToVec3(Vector3D v) => new(v.X, v.Y, v.Z);
    public static Vector3D ToVector3D(Vec3 v) => new(v.X, v.Y, v.Z);
}
