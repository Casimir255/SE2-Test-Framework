using SE2.TestFramework.Protocol;
using SE2Core;

namespace SE2.TestFramework.Agent.Game;

/// <summary>M2 methods: plugins under test, logs and errors. None of them need a world.</summary>
internal static partial class AgentMethods
{
    private static void RegisterM2(RpcServer rpc)
    {
        rpc.Register(Methods.PluginsList, (_, _) => Guarded(Hooks.PluginsList, () =>
            Task.FromResult<object>(PluginMonitor.Plugins), needsWorld: false));

        rpc.Register(Methods.PluginsPatches, (req, _) => Guarded(Hooks.PluginsPatches, () =>
            Task.FromResult<object>(PatchReader.Read(AppDomain.CurrentDomain.GetAssemblies(), typeof(AgentMethods).Assembly, req.ParamsAs<PatchesParams>())),
            needsWorld: false));

        rpc.Register(Methods.LogMark, (req, _) => Guarded(Hooks.LogMark, () =>
        {
            if (req.ParamsAs<LogMarkParams>().Label is { Length: > 0 } label)
                Log.Write($"mark: {label}");
            return Task.FromResult<object>(new LogMark { Mark = PluginMonitor.Buffer.Mark, Time = DateTimeOffset.Now });
        }, needsWorld: false));

        rpc.Register(Methods.LogRead, (req, _) => Guarded(Hooks.LogRead, () =>
        {
            var p = req.ParamsAs<LogReadParams>();
            if (p.Limit <= 0)
                throw new RpcException(ErrorCodes.InvalidParams, "limit must be > 0.");
            return Task.FromResult<object>(PluginMonitor.Buffer.Read(p));
        }, needsWorld: false));

        rpc.Register(Methods.ErrorsSince, (req, _) => Guarded(Hooks.ErrorsSince, () =>
        {
            string? warning = Hooks.GameLog.On ? null : $"The agent can't watch the game log on this build: {Hooks.GameLog.OffReason}";
            return Task.FromResult<object>(PluginMonitor.Buffer.Errors(req.ParamsAs<ErrorsSinceParams>(), warning));
        }, needsWorld: false));
    }
}
