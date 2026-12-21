using System.Text.Json;

namespace SE2.TestFramework.Protocol;

// ---- record.* ----

public sealed record RecordStartParams
{
    public const int MaxNameLength = 100;

    /// <summary>For the file and the test made from it. Default: the time.</summary>
    public string? Name { get; init; }
    /// <summary>Also record <see cref="RecordRules.Status"/>, which tools ask all the time.</summary>
    public bool IncludeStatus { get; init; }
    /// <summary>Drop the last recording, even when nobody got its calls yet.</summary>
    public bool Discard { get; init; }

    public string? Validate() => Name is { Length: > MaxNameLength } ? $"A recording's name has at most {MaxNameLength} characters." : null;
}

public sealed record RecordStopParams
{
    /// <summary>The caller doesn't keep the calls in the answer: until record.get, nobody has got them.</summary>
    public bool NotKept { get; init; }
}

public static class RecordRules
{
    /// <summary>Methods that only ask whether the game is there. Left out by default.</summary>
    public static readonly IReadOnlyList<string> Status = [Methods.Ping, Methods.WorldState];

    /// <summary>The recorder's own calls. Never recorded.</summary>
    public static readonly IReadOnlyList<string> Own = [Methods.RecordStart, Methods.RecordStop, Methods.RecordState, Methods.RecordGet];
}

/// <summary>The recording that runs, or the last one.</summary>
public sealed record RecordStateResult
{
    public bool Running { get; init; }
    /// <summary>Null when nothing was recorded since the game started.</summary>
    public string? Name { get; init; }
    public DateTimeOffset? StartedAt { get; init; }
    public DateTimeOffset? StoppedAt { get; init; }
    public int Calls { get; init; }
    /// <summary>Calls that were not kept, because the recording was full.</summary>
    public int Dropped { get; init; }
    /// <summary>Calls whose parameters or result were too large to keep.</summary>
    public int Cut { get; init; }
}

public sealed record RecordedCall
{
    /// <summary>1, 2, 3... in the order the calls came in.</summary>
    public int Seq { get; init; }
    public string Method { get; init; } = "";
    /// <summary>When it came in, in milliseconds since the recording started.</summary>
    public double AtMs { get; init; }
    /// <summary>Null when it had not finished yet.</summary>
    public double? DurationMs { get; init; }
    public JsonElement? Params { get; init; }
    public JsonElement? Result { get; init; }
    public JsonRpcError? Error { get; init; }
    /// <summary>The parameters were too large to keep.</summary>
    public bool ParamsCut { get; init; }
    /// <summary>The result was too large to keep.</summary>
    public bool ResultCut { get; init; }
}

/// <summary>What record.stop returns and se2test saves. Without the token: the recorder never sees it.</summary>
public sealed record Recording
{
    public const int CurrentFormat = 1;

    public int Format { get; init; } = CurrentFormat;
    public string Name { get; init; } = "";
    public DateTimeOffset StartedAt { get; init; }
    /// <summary>Null while it still runs.</summary>
    public DateTimeOffset? StoppedAt { get; init; }
    /// <summary>Calls that were not kept, because the recording was full. They came after the ones here.</summary>
    public int Dropped { get; init; }
    public List<RecordedCall> Calls { get; init; } = new();
}
