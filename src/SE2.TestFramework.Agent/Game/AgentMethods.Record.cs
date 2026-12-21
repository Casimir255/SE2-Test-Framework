using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Agent.Game;

/// <summary>record.*: the recorder itself is in RpcServer. None of them need a world.</summary>
internal static partial class AgentMethods
{
    private static void RegisterRecord(RpcServer rpc)
    {
        rpc.Register(Methods.RecordStart, (req, _) => Guarded(Hooks.RecordStart, () =>
            Task.FromResult<object>(rpc.Recorder.Start(req.ParamsAs<RecordStartParams>())), needsWorld: false));
        rpc.Register(Methods.RecordStop, (req, _) => Guarded(Hooks.RecordStop, () =>
            Task.FromResult<object>(rpc.Recorder.Stop(req.ParamsAs<RecordStopParams>())), needsWorld: false));
        rpc.Register(Methods.RecordState, (_, _) => Guarded(Hooks.RecordState, () =>
            Task.FromResult<object>(rpc.Recorder.State()), needsWorld: false));
        rpc.Register(Methods.RecordGet, (_, _) => Guarded(Hooks.RecordGet, () =>
            Task.FromResult<object>(rpc.Recorder.Get()), needsWorld: false));
    }
}
