using System.Diagnostics;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Simulation.GameSystems.AdminTools;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using SE2.TestFramework.Protocol;
using SE2Core;

namespace SE2.TestFramework.Agent.Game;

/// <summary>
/// The RPC methods. Each handler runs on a thread-pool thread, checks its feature and the world,
/// then marshals the game work through <see cref="Dispatch"/>.
/// </summary>
internal static partial class AgentMethods
{
    /// <summary>Server-tick time budget for one entities.query scan.</summary>
    private static readonly TimeSpan ScanBudget = TimeSpan.FromMilliseconds(20);

    public static string AgentVersion =>
        typeof(AgentMethods).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    public static void Register(RpcServer rpc)
    {
        rpc.Register(Methods.Ping, (_, _) => Task.FromResult<object?>(Ping()));

        rpc.Register(Methods.EntitiesQuery, (req, _) => Guarded(Hooks.Entities, async () =>
        {
            var p = req.ParamsAs<EntitiesQueryParams>();
            if ((p.Near == null) != (p.Radius == null))
                throw new RpcException(ErrorCodes.InvalidParams, "near and radius go together.");
            if (p.Limit <= 0)
                throw new RpcException(ErrorCodes.InvalidParams, "limit must be > 0.");
            return await Dispatch.OnServerTick(() => QueryEntities(p));
        }));

        rpc.Register(Methods.PlayerTeleport, (req, _) => Guarded(Hooks.Teleport, async () =>
        {
            if (req.Params == null)
                throw new RpcException(ErrorCodes.InvalidParams, "position is required.");
            return await TeleportAsync(req.ParamsAs<TeleportParams>());
        }));

        RegisterM1(rpc);
        RegisterM2(rpc);
        RegisterM3(rpc);
        RegisterBuilding(rpc);
        RegisterInventory(rpc);
        RegisterShip(rpc);
        RegisterCharacter(rpc);
        RegisterEnvironment(rpc);
        RegisterWorldSetup(rpc);
        RegisterEvents(rpc);
        RegisterRecord(rpc);
        RegisterMods(rpc);
    }

    /// <summary>
    /// Feature + world checks, and turns a game-update break (missing type/member at JIT time) into
    /// a clean FeatureUnavailable instead of an internal error.
    /// </summary>
    internal static async Task<object?> Guarded(Feature f, Func<Task<object>> body, bool needsWorld = true)
    {
        if (!f.On)
            throw new RpcException(ErrorCodes.FeatureUnavailable, $"'{f.Name}' is OFF in this game build: {f.OffReason}");
        if (needsWorld && !Sessions.WorldLoaded)
            throw new RpcException(ErrorCodes.NoWorldLoaded, "No world loaded. Load or create a world first.");
        try
        {
            return await body();
        }
        catch (Exception ex) when (ex is TypeLoadException or MissingMemberException or BadImageFormatException)
        {
            Log.Write($"{f.Name}: game API mismatch: {ex.Message}");
            throw new RpcException(ErrorCodes.FeatureUnavailable, $"'{f.Name}' does not match this game build: {ex.Message}");
        }
    }

    // ---------------- agent.ping (any thread: reads cached state only) ----------------

    private static PingResult Ping()
    {
        var features = new Dictionary<string, string>();
        foreach (var f in Feature.All.ToArray())
            features[f.Name] = f.On ? "ON" : $"OFF - {f.OffReason}";
        return new PingResult
        {
            AgentVersion = AgentVersion,
            GameVersion = GameVersion.Running?.ToString() ?? "unknown",
            WorldLoaded = Sessions.WorldLoaded,
            ClientSession = Sessions.Client != null,
            ServerSession = Sessions.Server != null,
            Features = features,
        };
    }

    // ---------------- entities.query (server scene thread) ----------------

    private static EntitiesQueryResult QueryEntities(EntitiesQueryParams p)
    {
        Session session = Sessions.Server ?? throw new RpcException(ErrorCodes.NoWorldLoaded, "No server session.");
        // Session reads assert off the scene's DCS thread (cookbook 4.0); Dispatch runs us in the
        // server Scene.Tick postfix, so this only trips if that ever changes.
        if (!session.Scene.IsCurrentThreadDCS())
            throw new RpcException(ErrorCodes.InternalError, "Not on the server scene's DCS thread.");

        Vector3D? near = p.Near is { } n ? new Vector3D(n.X, n.Y, n.Z) : null;
        if (!string.IsNullOrEmpty(p.Selector))
        {
            Entity? one = World.Resolve(session, ParseSelector(p.Selector));
            var list = one == null ? new List<EntityInfo>() : new List<EntityInfo> { World.Describe(one, false, p.IncludeComponents, near) };
            return new EntitiesQueryResult { Entities = list, TotalMatched = list.Count, Session = "server" };
        }
        double radius = p.Radius ?? 0;
        string? filter = string.IsNullOrEmpty(p.TypeContains) ? null : p.TypeContains;
        var matches = new List<EntityInfo>();
        int total = 0;
        bool truncated = false;
        var clock = Stopwatch.StartNew();

        foreach (Entity e in session.Entities)
        {
            // Stay inside a slice of the server tick: a big world with includeChildren is thousands of entities.
            if (clock.Elapsed > ScanBudget)
            {
                truncated = true;
                break;
            }
            // Every block is its own entity parented to its grid: skip children unless asked.
            if (!p.IncludeChildren && e.Data.Has<EntityParentData>())
                continue;
            if (!e.Data.TryGet<WorldTransform>(out var wt))
                continue;

            double? distance = null;
            if (near is { } c)
            {
                double dx = wt.Position.X - c.X, dy = wt.Position.Y - c.Y, dz = wt.Position.Z - c.Z;
                distance = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                if (distance > radius)
                    continue;
            }

            // Without a filter, entities past the limit are only counted (cheap); names are built
            // for the ones returned. Sorting by distance needs every candidate, so keep them all then.
            bool needed = filter != null || near != null || matches.Count < p.Limit;
            if (!needed)
            {
                total++;
                continue;
            }

            string[] components = ComponentNames(e);
            string typeName = Classify(components);
            // The type label only: matching component names too made "character" hit every grid
            // (grids carry character-related components). Exact component names: prefix "component:".
            if (filter != null && !MatchesFilter(filter, typeName, components))
                continue;

            total++;
            matches.Add(new EntityInfo
            {
                Id = e.DEntity.ToString(), // "index:version", unique while the entity lives
                TypeName = typeName,
                DisplayName = World.NameOf(e),
                Position = ToVec3(wt.Position),
                Distance = distance,
                Components = p.IncludeComponents ? components : null,
            });
        }

        IEnumerable<EntityInfo> ordered = near != null ? matches.OrderBy(m => m.Distance) : matches;
        return new EntitiesQueryResult
        {
            Entities = ordered.Take(p.Limit).ToList(),
            TotalMatched = total,
            Truncated = truncated,
            Session = "server",
        };
    }

    internal static string[] ComponentNames(Entity e)
    {
        var comps = e.Components;
        var names = new string[comps.Length];
        for (int i = 0; i < comps.Length; i++)
            names[i] = comps[i].GetType().Name;
        return names;
    }

    private static bool MatchesFilter(string filter, string typeName, string[] components)
    {
        const string prefix = "component:";
        if (filter.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            string name = filter[prefix.Length..];
            return components.Any(c => c.Equals(name, StringComparison.OrdinalIgnoreCase));
        }
        return typeName.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A short, human type name from the entity's components (first marker in table order wins).</summary>
    internal static string Classify(string[] components)
    {
        foreach (var (marker, label) in TypeMarkers)
            foreach (var c in components)
                if (c == marker)
                    return label;
        foreach (var c in components)
            if (!GenericComponents.Contains(c))
                return c.EndsWith("Component", StringComparison.Ordinal) ? c[..^"Component".Length] : c;
        return "Entity";
    }

    // Component names of top-level entities, as "entities --components" prints them.
    private static readonly (string Marker, string Label)[] TypeMarkers =
    {
        ("CubeGridComponent", "CubeGrid"),
        ("CharacterComponent", "Character"),
        ("VoxelPlanetComponent", "Planet"),
        ("VoxelPhysicsComponent", "Voxel"),
        ("EncounterComponent", "Encounter"),
        ("ServerSpectatorComponent", "Spectator"),
        ("SafeZoneComponent", "SafeZone"),
    };

    private static readonly HashSet<string> GenericComponents = new(StringComparer.Ordinal)
    {
        "WorldTransformComponent", "HierarchyComponent", "ModelComponent", "OwnershipComponent",
    };

    private static string? DisplayNameOf(Entity e)
    {
        try
        {
            if (e.TryGet<CubeGridComponent>() is { } grid)
                return grid.DisplayName.ToString();
        }
        catch (Exception) { /* entity without a default tag for the type: no name */ }
        return null;
    }

    // ---------------- player.teleport ----------------
    //
    // Mirrors the game's own debug teleport (AnalyticsPositionHeatmapDebugScreen.TeleportPlayerToAsync
    // in Game2.Client, 4.1.1.97): take the local player's bottom controllable on the CLIENT and
    // send the admin network story EntityAdmin.TeleportEntity(entity, WorldTransform). The story runs
    // on the server, which calls entity.Data.Teleport(...) and replicates the move back.
    //
    // Threads: everything that touches the client scene runs in the client Scene.Tick postfix (its
    // DCS thread). The story is fire-and-forget with SkipWait() - the Keen-sanctioned way to not await
    // it - and success is judged by polling the client entity's position.

    private sealed record ClientTarget(Entity Entity, string TypeName, WorldTransform Before);

    private static async Task<TeleportResult> TeleportAsync(TeleportParams p)
    {
        if ((p.Position == null) == string.IsNullOrEmpty(p.To))
            throw new RpcException(ErrorCodes.InvalidParams, "Give either position or to (an entity selector).");
        Vec3 basePos = p.Position ?? await Dispatch.OnServerTick(() =>
        {
            Session server = Sessions.Server ?? throw new RpcException(ErrorCodes.NoWorldLoaded, "No server session.");
            Entity target = World.ResolveOrThrow(server, p.To!);
            return target.Data.TryGet<WorldTransform>(out var twt) ? World.ToVec3(twt.Position)
                : throw new RpcException(ErrorCodes.NotFound, $"{p.To} has no position.");
        });
        Vec3 want = p.Offset is { } o ? new Vec3(basePos.X + o.X, basePos.Y + o.Y, basePos.Z + o.Z) : basePos;
        var goalPos = World.ToVector3D(want);
        Quaternion? wantedRotation = p.Orientation is { } q ? new Quaternion((float)q.X, (float)q.Y, (float)q.Z, (float)q.W) : null;

        ClientTarget target = await Dispatch.OnClientTick(() =>
        {
            var t = FindLocalControlled();
            // Keep the current rotation unless one was asked for.
            var goal = new WorldTransform(goalPos, wantedRotation ?? t.Before.Orientation);
            EntityAdmin.TeleportEntity(targetTransform: goal, entity: t.Entity).SkipWait();
            return t;
        });

        // The client copy moves once the server has applied and replicated the teleport.
        Vec3? after = null;
        for (int i = 0; i < 30; i++)
        {
            await Task.Delay(100);
            if (!Sessions.WorldLoaded)
                throw new RpcException(ErrorCodes.NoWorldLoaded, "The world was unloaded during the teleport.");
            after = await Dispatch.OnClientTick(() => ReadPosition(target.Entity));
            if (after != null && after.DistanceTo(want) < 1.0)
                break;
        }

        bool ok = after != null && after.DistanceTo(want) < 2.0;
        return new TeleportResult
        {
            Ok = ok,
            Before = ToVec3(target.Before.Position),
            After = after,
            Entity = target.TypeName,
            Note = after == null
                ? "Teleport sent, but the entity is gone (died, respawned or was removed) so the result can't be read."
                : ok ? (target.TypeName == "Character" ? null : $"Moved the {target.TypeName} the player controls, as the game's own teleport does.")
                     : $"Teleport sent, but the entity is {after.DistanceTo(want):0.0} m from the target after 3 s.",
        };
    }

    /// <summary>Client tick only.</summary>
    private static ClientTarget FindLocalControlled()
    {
        Session client = Sessions.Client ?? throw new RpcException(ErrorCodes.NoWorldLoaded, "No client session.");
        var players = client.SessionComponents.TryGet<ClientPlayersSessionComponent>()
            ?? throw new RpcException(ErrorCodes.FeatureUnavailable, "ClientPlayersSessionComponent not found on the client session.");
        var controller = players.LocalPlayerController
            ?? throw new RpcException(ErrorCodes.NotFound, "No local player controller yet.");
        IControllable bottom = controller.GetBottomControllable()
            ?? throw new RpcException(ErrorCodes.NotFound, "The local player controls nothing (dead or respawning?).");
        Entity entity = bottom.Entity;
        if (!entity.Data.TryGet<WorldTransform>(out var before))
            throw new RpcException(ErrorCodes.NotFound, "The controlled entity has no world transform.");
        return new ClientTarget(entity, Classify(ComponentNames(entity)), before);
    }

    /// <summary>Client tick only. Null once the entity is no longer alive in the client scene.</summary>
    private static Vec3? ReadPosition(Entity e)
    {
        Session? client = Sessions.Client;
        if (client == null || !World.InScene(client, e))
            return null;
        return e.Data.TryGet<WorldTransform>(out var wt) ? ToVec3(wt.Position) : null;
    }

    private static Vec3 ToVec3(Vector3D v) => new(v.X, v.Y, v.Z);
}
