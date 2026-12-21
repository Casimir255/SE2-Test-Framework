using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Agent.Game;

/// <summary>M1 methods: lookups, simulation control, waits, grids and worlds.</summary>
internal static partial class AgentMethods
{
    private const int MaxStepFrames = 3600;

    private static void RegisterM1(RpcServer rpc)
    {
        // ---- lookups ----
        rpc.Register(Methods.EntitiesGet, (req, _) => Guarded(Hooks.EntitiesGet, async () =>
        {
            var p = req.ParamsAs<EntitySelectorParams>();
            var sel = ParseSelector(p.Selector);
            return await Dispatch.OnServerTick(() =>
            {
                Session server = Server();
                Entity e = World.Resolve(server, sel) ?? throw new RpcException(ErrorCodes.NotFound, $"No entity matches {sel}.");
                return World.Describe(e, full: true, p.IncludeComponents);
            });
        }));

        rpc.Register(Methods.EntitiesDelete, (req, _) => Guarded(Hooks.EntitiesDelete, async () =>
        {
            var sel = ParseSelector(req.ParamsAs<EntitySelectorParams>().Selector);
            if (sel.Kind == SelectorKind.LocalPlayer)
                throw new RpcException(ErrorCodes.InvalidParams, "Refusing to delete the player.");
            return await Dispatch.OnServerTick(() => DeleteGrid(Server(), sel));
        }));

        rpc.Register(Methods.PlayerGet, (_, _) => Guarded(Hooks.PlayerGet, async () =>
        {
            // Fresh client view first (identity, name), then the server copy of the character.
            await Dispatch.OnClientTick(() => { World.RefreshClientPlayer(); return true; });
            return await Dispatch.OnServerTick(() => World.DescribePlayer(Server()));
        }));

        // ---- simulation ----
        rpc.Register(Methods.SimState, (_, _) => Guarded(Hooks.SimState, async () =>
            await Dispatch.OnServerTick(() => Sim.State(Server()))));
        rpc.Register(Methods.SimPause, (_, _) => Guarded(Hooks.SimPause, async () =>
            await Dispatch.OnServerTick(() => Sim.SetPaused(Server(), true))));
        rpc.Register(Methods.SimResume, (_, _) => Guarded(Hooks.SimResume, async () =>
            await Dispatch.OnServerTick(() => Sim.SetPaused(Server(), false))));
        rpc.Register(Methods.SimStep, (req, _) => Guarded(Hooks.SimStep, async () =>
        {
            int frames = req.Params == null ? 1 : req.ParamsAs<SimStepParams>().Frames;
            if (frames is < 1 or > MaxStepFrames)
                throw new RpcException(ErrorCodes.InvalidParams, $"frames must be 1..{MaxStepFrames}.");
            Task<SimState> done = await Dispatch.OnServerTick(() => Sim.BeginStep(Server(), frames));
            // One server tick per engine frame; allow for a slow (loading, 10 fps) game.
            var timeout = TimeSpan.FromSeconds(10 + frames / 10.0);
            if (await Task.WhenAny(done, Task.Delay(timeout)) != done)
            {
                // Don't leave the step armed: it would re-pause the game whenever it finally ends.
                try { await Dispatch.OnServerTick(() => { Sim.CancelStep(Server(), "timed out"); return true; }); }
                catch (RpcException) { }
                throw new RpcException(ErrorCodes.EngineTimeout, $"Step of {frames} frames did not finish in {timeout.TotalSeconds:0}s.");
            }
            return await done;
        }));

        // ---- waits ----
        rpc.Register(Methods.WaitUntil, (req, _) => Guarded(Hooks.WaitUntil, async () =>
        {
            if (req.Params == null)
                throw new RpcException(ErrorCodes.InvalidParams, "condition is required.");
            return await Waits.WaitAsync(req.ParamsAs<WaitParams>());
        }));

        RegisterGrids(rpc);
        RegisterWorlds(rpc);
    }

    internal static EntitySelector ParseSelector(string? text)
    {
        try { return EntitySelector.Parse(text ?? ""); }
        catch (FormatException ex) { throw new RpcException(ErrorCodes.InvalidParams, ex.Message); }
    }

    /// <summary>Server tick only.</summary>
    internal static Session Server()
    {
        Session server = Sessions.Server ?? throw new RpcException(ErrorCodes.NoWorldLoaded, "No server session.");
        if (!server.Scene.IsCurrentThreadDCS())
            throw new RpcException(ErrorCodes.InternalError, "Not on the server scene's DCS thread.");
        return server;
    }

    /// <summary>
    /// Server tick. Grids only: removes the grid and every grid mechanically connected to it, the
    /// way the game's own delete does (BlockPlacerNetworkStories.TryDelete, 4.1.1.97:
    /// GetAllGridsInShip then Session.MarkEntityForClose each).
    /// </summary>
    private static DeleteResult DeleteGrid(Session server, EntitySelector sel)
    {
        Entity e = World.Resolve(server, sel) ?? throw new RpcException(ErrorCodes.NotFound, $"No entity matches {sel}.");
        var grid = World.Find<CubeGridComponent>(e)
            ?? throw new RpcException(ErrorCodes.InvalidParams, $"{sel} is a {Classify(ComponentNames(e))}; only grids can be deleted.");
        Entity[] ship = grid.GetAllGridsInShip().ToArray();
        if (World.ServerLocalCharacter(server) is { } me
            && World.Find<Keen.Game2.Simulation.WorldObjects.Shared.SeatableComponent>(me)?.CurrentSeat is { } seat
            && World.GridOf(server, seat.Entity) is { } seatGrid && ship.Contains(seatGrid))
            throw new RpcException(ErrorCodes.InvalidParams, "Refusing to delete the grid the player is seated in.");
        var ids = new List<string>();
        foreach (Entity g in ship)
        {
            ids.Add(g.DEntity.ToString());
            server.MarkEntityForClose(g);
        }
        return new DeleteResult { Deleted = ids.Count, Ids = ids };
    }
}
