using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Agent;

/// <summary>
/// Keeps the calls <see cref="RpcServer"/> gets, whoever sends them, while a recording runs. Lives as long as the game,
/// so a recording goes on through world loads. Plain .NET, any thread. Memory is bounded: the first calls are kept.
/// </summary>
public sealed class Recorder(int maxCalls = Recorder.DefaultMaxCalls, int maxBytesPerValue = Recorder.DefaultMaxBytesPerValue, long maxBytes = Recorder.DefaultMaxBytes)
{
    public const int DefaultMaxCalls = 2000;
    /// <summary>For one call's parameters or result, as JSON.</summary>
    public const int DefaultMaxBytesPerValue = 1_000_000;
    /// <summary>For a whole recording.</summary>
    public const long DefaultMaxBytes = 32_000_000;
    private const int MaxMethodLength = 200, MaxErrorLength = 2000;

    private readonly object _gate = new();
    private Session? _last;

    /// <summary>One recording. Everything in it is guarded by _gate.</summary>
    private sealed class Session(string name, bool includeStatus)
    {
        public readonly string Name = name;
        public readonly bool IncludeStatus = includeStatus;
        public readonly DateTimeOffset StartedAt = DateTimeOffset.Now;
        public readonly long Start = Stopwatch.GetTimestamp();
        public DateTimeOffset? StoppedAt;
        public readonly List<RecordedCall> Calls = new();
        public int Dropped;
        public long Bytes;
        /// <summary>Somebody has all its calls.</summary>
        public bool Fetched;
    }

    public RecordStateResult Start(RecordStartParams p)
    {
        if (p.Validate() is { } problem)
            throw new RpcException(ErrorCodes.InvalidParams, problem);
        lock (_gate)
        {
            if (_last is { StoppedAt: null } running)
                throw new RpcException(ErrorCodes.InvalidParams, $"The recording '{running.Name}' already runs, since {running.StartedAt:HH:mm:ss}. End it with {Methods.RecordStop} first.");
            if (_last is { Fetched: false, Calls.Count: > 0 } lost && !p.Discard)
                throw new RpcException(ErrorCodes.InvalidParams, $"Nobody has got the last recording, '{lost.Name}', yet ({lost.Calls.Count} calls). Save or export it first, or start with discard to lose it.");
            string name = string.IsNullOrWhiteSpace(p.Name) ? $"recording {DateTime.Now:yyyy-MM-dd HH-mm-ss}" : p.Name.Trim();
            _last = new Session(name, p.IncludeStatus);
            return StateLocked();
        }
    }

    /// <summary>Ends the recording and returns it. <see cref="Get"/> still has it until the next one starts.</summary>
    public Recording Stop(RecordStopParams? p = null)
    {
        lock (_gate)
        {
            if (_last is not { StoppedAt: null } running)
                throw new RpcException(ErrorCodes.NotFound, _last == null
                    ? $"No recording runs. Start one with {Methods.RecordStart}."
                    : $"No recording runs. The last one, '{_last.Name}', is still there: {Methods.RecordGet}.");
            running.StoppedAt = DateTimeOffset.Now;
            running.Fetched = p is not { NotKept: true };
            return ToRecording(running);
        }
    }

    /// <summary>The recording that runs, so far, or else the last one.</summary>
    public Recording Get()
    {
        lock (_gate)
        {
            Session last = _last ?? throw new RpcException(ErrorCodes.NotFound, $"Nothing was recorded since the game started. Start with {Methods.RecordStart}.");
            last.Fetched = last.StoppedAt != null;
            return ToRecording(last);
        }
    }

    public RecordStateResult State()
    {
        lock (_gate)
            return StateLocked();
    }

    /// <summary>Records a call that starts, and returns what to give its answer to. Null when it is not recorded.</summary>
    public Action<JsonRpcResponse>? Begin(string method, JsonElement? parameters)
    {
        if (RecordRules.Own.Contains(method))
            return null;
        lock (_gate)
        {
            if (_last is not { StoppedAt: null } session || (!session.IncludeStatus && RecordRules.Status.Contains(method)))
                return null;
            if (session.Calls.Count >= maxCalls)
            {
                session.Dropped++;
                return null;
            }
            JsonElement? kept = Keep(session, parameters);
            long now = Stopwatch.GetTimestamp();
            session.Calls.Add(new RecordedCall
            {
                Seq = session.Calls.Count + 1,
                Method = Shorten(method, MaxMethodLength),
                AtMs = Stopwatch.GetElapsedTime(session.Start, now).TotalMilliseconds,
                Params = kept,
                ParamsCut = parameters != null && kept == null,
            });
            int index = session.Calls.Count - 1;
            return response => End(session, index, Stopwatch.GetElapsedTime(now).TotalMilliseconds, response);
        }
    }

    private void End(Session session, int index, double milliseconds, JsonRpcResponse response)
    {
        lock (_gate)
        {
            // Also after the recording was stopped: Get then has the answer.
            JsonElement? kept = Keep(session, response.Result);
            session.Calls[index] = session.Calls[index] with
            {
                DurationMs = milliseconds,
                Result = kept,
                ResultCut = response.Result != null && kept == null,
                Error = response.Error is { } e ? new JsonRpcError { Code = e.Code, Message = Shorten(e.Message, MaxErrorLength) } : null,
            };
        }
    }

    /// <summary>Null when the value is too large.</summary>
    private JsonElement? Keep(Session session, JsonElement? value)
    {
        if (value is not { ValueKind: not JsonValueKind.Undefined } json)
            return null;
        int size = JsonMarshal.GetRawUtf8Value(json).Length;
        if (size > maxBytesPerValue || session.Bytes + size > maxBytes)
            return null;
        session.Bytes += size;
        return json;
    }

    private static string Shorten(string text, int length) => text.Length <= length ? text : text[..length] + "...";

    private RecordStateResult StateLocked() => _last is not { } s ? new RecordStateResult() : new RecordStateResult
    {
        Running = s.StoppedAt == null,
        Name = s.Name,
        StartedAt = s.StartedAt,
        StoppedAt = s.StoppedAt,
        Calls = s.Calls.Count,
        Dropped = s.Dropped,
        Cut = s.Calls.Count(c => c.ParamsCut || c.ResultCut),
    };

    private static Recording ToRecording(Session s) => new()
    {
        Name = s.Name,
        StartedAt = s.StartedAt,
        StoppedAt = s.StoppedAt,
        Dropped = s.Dropped,
        Calls = [.. s.Calls],
    };
}
