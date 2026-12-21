using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Agent.Game;

/// <summary>M3 methods: game events and screenshots.</summary>
internal static partial class AgentMethods
{
    private static void RegisterEvents(RpcServer rpc)
    {
        rpc.Register(Methods.EventsMark, (_, _) => Guarded(Hooks.EventsMark, () =>
            Task.FromResult<object>(new EventMark { Mark = Events.Buffer.Mark, Time = DateTimeOffset.Now }), needsWorld: false));

        rpc.Register(Methods.EventsRead, (req, _) => Guarded(Hooks.EventsRead, async () =>
        {
            var p = req.ParamsAs<EventsReadParams>();
            Check(p.Validate());
            return Events.Buffer.Read(await FilterAsync(p.Type, p.Entity), p.Since, p.Limit, Events.Unwatched(p.Type));
        }, needsWorld: false));

        rpc.Register(Methods.EventsWait, (req, ct) =>
        {
            // Before anything else, so nothing that happens from here on is missed.
            long now = Events.Buffer.Mark;
            return Guarded(Hooks.EventsWait, async () =>
            {
                var p = req.ParamsAs<EventsWaitParams>();
                Check(p.Validate());
                if (!Events.WatchesAny(p.Type))
                    throw new RpcException(ErrorCodes.FeatureUnavailable, Events.Unwatched(p.Type)!);
                EventFilter filter = await FilterAsync(p.Type, p.Entity);
                string what = $"{p.Type} event{(p.Entity == null ? "" : $" for {p.Entity}")}";
                return await Events.Buffer.WaitAsync(filter, p.Since ?? now, TimeSpan.FromMilliseconds(p.TimeoutMs), what, ct);
            });
        });

        rpc.Register(Methods.Screenshot, (req, _) => Guarded(Hooks.Screenshot, async () =>
        {
            var p = req.ParamsAs<ScreenshotParams>();
            Check(p.Validate());
            return await Screenshots.TakeAsync(p);
        }));
    }

    /// <summary>Only player:local asks the game, once: who that is.</summary>
    private static async Task<EventFilter> FilterAsync(string? type, string? entity)
    {
        if (entity == null || EntitySelector.Parse(entity).Kind != SelectorKind.LocalPlayer)
            return new EventFilter(type, entity);
        if (!Sessions.WorldLoaded)
            throw new RpcException(ErrorCodes.NoWorldLoaded, "player:local needs a loaded world. Use the player's name.");
        var (id, name) = await Dispatch.OnServerTick(() =>
        {
            var character = World.ServerLocalCharacter(Server());
            return (character?.DEntity.ToString(), (character == null ? null : World.NameOf(character)) ?? World.LocalPlayer?.Name);
        });
        if (id == null && name == null)
            throw new RpcException(ErrorCodes.NotFound, "The local player has no character and no name yet.");
        return new EventFilter(type, entity, id, name);
    }
}
