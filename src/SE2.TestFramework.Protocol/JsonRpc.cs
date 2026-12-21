using System.Text.Json;
using System.Text.Json.Serialization;

namespace SE2.TestFramework.Protocol;

/// <summary>JSON-RPC 2.0 request. <see cref="Id"/> is kept raw so numbers and strings round-trip.</summary>
public sealed record JsonRpcRequest
{
    [JsonPropertyName("jsonrpc")] public string JsonRpc { get; init; } = "2.0";
    [JsonPropertyName("id")] public JsonElement? Id { get; init; }
    [JsonPropertyName("method")] public string Method { get; init; } = "";
    [JsonPropertyName("params")] public JsonElement? Params { get; init; }
    /// <summary>
    /// Not part of JSON-RPC. The <see cref="WorldStateResult.WorldId"/> the call is meant for: the agent refuses it with
    /// <see cref="ErrorCodes.WorldChanged"/> when another world is open, or that one is not the agent's any more.
    /// </summary>
    [JsonPropertyName("world")] public string? World { get; init; }

    public static JsonRpcRequest Create(long id, string method, object? parameters = null) => new()
    {
        Id = JsonSerializer.SerializeToElement(id, Json.Options),
        Method = method,
        Params = parameters == null ? null : JsonSerializer.SerializeToElement(parameters, parameters.GetType(), Json.Options),
    };

    /// <summary>Deserializes <see cref="Params"/>; missing params give a default instance.</summary>
    public T ParamsAs<T>() where T : new() =>
        Params is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } p
            ? p.Deserialize<T>(Json.Options) ?? new T()
            : new T();
}

public sealed record JsonRpcError
{
    [JsonPropertyName("code")] public int Code { get; init; }
    [JsonPropertyName("message")] public string Message { get; init; } = "";
    [JsonPropertyName("data")] public JsonElement? Data { get; init; }
}

/// <summary>JSON-RPC 2.0 response: exactly one of <see cref="Result"/> / <see cref="Error"/> is set.</summary>
public sealed record JsonRpcResponse
{
    [JsonPropertyName("jsonrpc")] public string JsonRpc { get; init; } = "2.0";
    [JsonPropertyName("id")] public JsonElement? Id { get; init; }
    [JsonPropertyName("result")] public JsonElement? Result { get; init; }
    [JsonPropertyName("error")] public JsonRpcError? Error { get; init; }

    public static JsonRpcResponse Ok(JsonElement? id, object? result) => new()
    {
        Id = id,
        Result = JsonSerializer.SerializeToElement(result, result?.GetType() ?? typeof(object), Json.Options),
    };

    public static JsonRpcResponse Fail(JsonElement? id, int code, string message) => new()
    {
        Id = id,
        Error = new JsonRpcError { Code = code, Message = message },
    };

    public T? ResultAs<T>() => Result is { } r ? r.Deserialize<T>(Json.Options) : default;
}

/// <summary>Standard JSON-RPC codes plus the framework's own (-32000..-32099 is the server range).</summary>
public static class ErrorCodes
{
    public const int ParseError = -32700;
    public const int InvalidRequest = -32600;
    public const int MethodNotFound = -32601;
    public const int InvalidParams = -32602;
    public const int InternalError = -32603;

    /// <summary>The method needs a loaded world and none is loaded (main menu, loading screen).</summary>
    public const int NoWorldLoaded = -32001;
    /// <summary>The method's game feature is OFF (its hooks/members are missing in this game build).</summary>
    public const int FeatureUnavailable = -32002;
    /// <summary>The engine thread did not run the command in time.</summary>
    public const int EngineTimeout = -32003;
    /// <summary>Missing or wrong bearer token.</summary>
    public const int Unauthorized = -32004;
    /// <summary>The world is loaded but the thing asked for isn't there (no local character, unknown id).</summary>
    public const int NotFound = -32005;
    /// <summary>A plugin's own [TestRpc] method threw, or returned something that isn't plain data.</summary>
    public const int PluginMethodFailed = -32006;
    /// <summary>The world the call was meant for is gone, or is the player's now. Nothing was done.</summary>
    public const int WorldChanged = -32007;
}

public static class Json
{
    /// <summary>Serializer settings used on both sides of the wire.</summary>
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    public static readonly JsonSerializerOptions Indented = new(Options) { WriteIndented = true };
}
