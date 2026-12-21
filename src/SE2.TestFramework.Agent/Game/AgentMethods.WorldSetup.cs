using SE2.TestFramework.Protocol;
using SE2Core;

namespace SE2.TestFramework.Agent.Game;

/// <summary>M3 methods: the world's mode and content mods. world.load and world.create take both too.</summary>
internal static partial class AgentMethods
{
    private static void RegisterWorldSetup(RpcServer rpc)
    {
        rpc.Register(Methods.WorldMode, (req, _) => Guarded(Hooks.WorldMode, async () =>
        {
            var p = req.Params == null ? new WorldModeParams() : req.ParamsAs<WorldModeParams>();
            Check(p.Validate());
            WorldStateResult state = Worlds.State();
            if (p.Mode != null && !p.Force && state is { State: "loaded", LoadedByAgent: false })
                throw new RpcException(ErrorCodes.InvalidParams,
                    "This world was not loaded by the agent (it is the player's own), and its next save would keep the new mode. Pass force to change it anyway.");
            // Looked at again where the mode is set.
            if (p.Mode != null && !p.Force)
                ExpectedWorld.Id ??= state.WorldId ?? "gone";
            return await WorldSetup.ModeAsync(p.Mode);
        }));

        rpc.Register(Methods.ModsList, (_, _) => Guarded(Hooks.ModsList,
            async () => await WorldSetup.ListModsAsync(), needsWorld: false));
    }

    /// <summary>Checks the mods before anything loads; the mode is set once the world is up.</summary>
    private static async Task<WorldStateResult> LoadWorldAsync(WorldInfo world, string? mode, List<string>? mods)
    {
        if (mode != null)
            Require(Hooks.WorldMode);
        if (mods != null)
            Require(Hooks.ModsList);
        // Before the mods: the game looks for them while it starts.
        await Worlds.WaitForMenuAsync();
        var modList = mods == null ? null : await WorldSetup.ResolveModsAsync(mods);

        WorldStateResult state = await Worlds.LoadAsync(world, modList);
        // From here on only for this world: the player may open another one at any time.
        ExpectedWorld.Id = state.WorldId ?? "gone";
        try
        {
            if (modList != null)
                state = state with { Mods = await WorldSetup.VerifyModsAsync(modList) };
            if (mode != null)
            {
                var result = await WorldSetup.ModeAfterLoadAsync(mode);
                state = state with { Mode = result.Mode, Note = result.Note };
            }
            return state;
        }
        catch (Exception ex)
        {
            // Not a world with the wrong mods or mode: the next load would be refused too. Only if it is still ours.
            Log.Write($"world setup failed after the load, unloading: {ex.Message}");
            try { await Worlds.UnloadAsync(force: false); }
            catch (Exception unload) { Log.Write($"unload failed: {unload.Message}"); }
            throw;
        }
    }

    private static void Require(Feature f)
    {
        if (!f.On)
            throw new RpcException(ErrorCodes.FeatureUnavailable, $"'{f.Name}' is OFF in this game build: {f.OffReason}");
    }
}
