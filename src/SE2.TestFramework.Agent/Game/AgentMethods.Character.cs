using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Agent.Game;

/// <summary>M3 methods: a character's stats, death, respawn and jetpack.</summary>
internal static partial class AgentMethods
{
    private static void RegisterCharacter(RpcServer rpc)
    {
        rpc.Register(Methods.CharacterGet, (req, _) => Guarded(Hooks.CharacterGet, async () =>
        {
            string? who = req.ParamsAs<CharacterParams>().Character;
            return await Dispatch.OnServerTick(() => Characters.State(Server(), who));
        }));

        rpc.Register(Methods.CharacterSet, (req, _) => Guarded(Hooks.CharacterSet, async () =>
        {
            var p = req.ParamsAs<CharacterSetParams>();
            Check(p.Validate());
            return await Dispatch.OnServerTick(() => Characters.Set(Server(), p));
        }));

        rpc.Register(Methods.CharacterKill, (req, _) => Guarded(Hooks.CharacterKill, async () =>
            await Characters.KillAsync(req.ParamsAs<CharacterParams>().Character)));

        rpc.Register(Methods.CharacterJetpack, (req, _) => Guarded(Hooks.CharacterJetpack, async () =>
        {
            var p = req.ParamsAs<CharacterJetpackParams>();
            if (p.On != null && Sim.Paused)
                throw new RpcException(ErrorCodes.InvalidParams, $"The simulation is paused, so the jetpack can't switch. Call {Methods.SimResume} first.");
            var r = await Dispatch.OnServerTick(() => Characters.Jetpack(Server(), p.Character, p.On));
            if (!r.Changed)
                return r;
            await SettleAsync(); // the client predicts the player's movement: see whether the change lasts
            var now = await Dispatch.OnServerTick(() => Characters.Jetpack(Server(), $"id:{r.Id}", null));
            return now with { Changed = true, Note = now.Jetpack == p.On ? null : "The game switched it back at once." };
        }));

        rpc.Register(Methods.PlayerRespawn, (req, _) => Guarded(Hooks.PlayerRespawn, async () =>
        {
            var p = req.ParamsAs<PlayerRespawnParams>();
            Check(p.Validate());
            var r = await Characters.RespawnAsync(p.Force);
            var notes = new List<string>();
            if (r.Note != null)
                notes.Add(r.Note);
            if (p.Position is { } position)
            {
                // The player is alive by now, so a failed move is a note, not an error.
                string? problem;
                try
                {
                    var moved = await TeleportAsync(new TeleportParams { Position = position });
                    problem = moved.Ok ? null : moved.Note;
                }
                catch (RpcException ex) { problem = ex.Message; }
                if (problem != null)
                    notes.Add($"Moving the new character failed: {problem}");
            }
            return new PlayerRespawnResult
            {
                Character = await Dispatch.OnServerTick(() => Characters.Describe(r.Character)),
                PreviousId = r.PreviousId,
                Killed = r.Killed,
                Note = notes.Count > 0 ? string.Join(' ', notes) : null,
            };
        }));
    }
}
