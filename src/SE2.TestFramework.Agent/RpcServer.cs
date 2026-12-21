using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Agent;

/// <summary>Thrown by method handlers to return a specific JSON-RPC error.</summary>
public sealed class RpcException(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}

/// <summary>
/// Localhost JSON-RPC 2.0 endpoint (POST /rpc, bearer token). Plain .NET, no game types: handlers
/// that need the game marshal onto the engine/server thread themselves (Game\Dispatch.cs).
/// Requests are served on thread-pool threads, never on a game thread.
/// </summary>
public sealed class RpcServer : IDisposable
{
    public delegate Task<object?> Handler(JsonRpcRequest request, CancellationToken ct);

    private readonly Dictionary<string, Handler> _handlers = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _cts = new();
    private HttpListener? _listener;
    private Task? _loop;

    public int Port { get; private set; }
    public string Token { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();

    /// <summary>Optional log sink (the agent passes SE2Core's Log.Write).</summary>
    public Action<string>? Log { get; init; }

    /// <summary>Sees every call. Only method, parameters and answer, never the token.</summary>
    public Recorder Recorder { get; init; } = new();

    /// <summary>Throws when the open world is not the one a request names (<see cref="JsonRpcRequest.World"/>).</summary>
    public Func<string, Task>? CheckWorld { get; init; }

    public void Register(string method, Handler handler) => _handlers[method] = handler;

    /// <summary>All methods must be registered before <see cref="Start"/>.</summary>
    public bool IsRegistered(string method) => _handlers.ContainsKey(method);

    /// <summary>Binds 127.0.0.1 on the first free port from <paramref name="firstPort"/> and starts serving.</summary>
    public void Start(int firstPort = ProtocolInfo.DefaultPort, int attempts = ProtocolInfo.PortAttempts)
    {
        Exception? last = null;
        for (int port = firstPort; port < firstPort + attempts; port++)
        {
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            try
            {
                listener.Start();
                _listener = listener;
                Port = port;
                break;
            }
            catch (HttpListenerException ex)
            {
                last = ex;
                listener.Close();
            }
        }
        if (_listener == null)
            throw new InvalidOperationException($"No free port in {firstPort}..{firstPort + attempts - 1}: {last?.Message}");
        _loop = Task.Run(AcceptLoop);
    }

    private async Task AcceptLoop()
    {
        var listener = _listener!;
        while (!_cts.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await listener.GetContextAsync().ConfigureAwait(false); }
            catch (Exception) when (_cts.IsCancellationRequested || !listener.IsListening) { return; }
            catch (Exception ex)
            {
                // Keep serving: a dead accept loop would leave the endpoint file pointing at nothing.
                Log?.Invoke($"RPC accept failed: {ex.Message}");
                await Task.Delay(100).ConfigureAwait(false);
                continue;
            }
            _ = Task.Run(() => Serve(ctx));
        }
    }

    private async Task Serve(HttpListenerContext ctx)
    {
        try
        {
            if (ctx.Request.HttpMethod != "POST" || ctx.Request.Url?.AbsolutePath != ProtocolInfo.RpcPath)
            {
                await Reply(ctx, 404, JsonRpcResponse.Fail(null, ErrorCodes.InvalidRequest, $"POST {ProtocolInfo.RpcPath} only."));
                return;
            }
            if (ctx.Request.Headers["Authorization"] != $"Bearer {Token}")
            {
                await Reply(ctx, 401, JsonRpcResponse.Fail(null, ErrorCodes.Unauthorized, "Missing or wrong bearer token (read it from the endpoint file)."));
                return;
            }

            string body;
            using (var reader = new StreamReader(ctx.Request.InputStream, ctx.Request.ContentEncoding))
                body = await reader.ReadToEndAsync().ConfigureAwait(false);

            var response = await HandleAsync(body, _cts.Token).ConfigureAwait(false);
            await Reply(ctx, 200, response);
        }
        catch (Exception ex)
        {
            Log?.Invoke($"RPC serve failed: {ex.Message}");
            try { ctx.Response.Abort(); } catch { /* client gone */ }
        }
    }

    /// <summary>Parses one request body and runs its handler. Public so tests can drive it without HTTP.</summary>
    public async Task<JsonRpcResponse> HandleAsync(string body, CancellationToken ct = default)
    {
        JsonRpcRequest? request;
        try { request = JsonSerializer.Deserialize<JsonRpcRequest>(body, Json.Options); }
        catch (JsonException ex) { return JsonRpcResponse.Fail(null, ErrorCodes.ParseError, $"Invalid JSON: {ex.Message}"); }

        if (request == null || request.JsonRpc != "2.0" || string.IsNullOrEmpty(request.Method))
            return JsonRpcResponse.Fail(request?.Id, ErrorCodes.InvalidRequest, "Expected a JSON-RPC 2.0 request with a method.");

        Action<JsonRpcResponse>? record = Recorder.Begin(request.Method, request.Params);
        JsonRpcResponse response = await RunAsync(request, ct).ConfigureAwait(false);
        record?.Invoke(response);
        return response;
    }

    private async Task<JsonRpcResponse> RunAsync(JsonRpcRequest request, CancellationToken ct)
    {
        if (!_handlers.TryGetValue(request.Method, out var handler))
            return JsonRpcResponse.Fail(request.Id, ErrorCodes.MethodNotFound, $"Unknown method '{request.Method}'.");

        try
        {
            if (!string.IsNullOrEmpty(request.World))
            {
                if (CheckWorld == null)
                    throw new RpcException(ErrorCodes.FeatureUnavailable, "This agent can't tell worlds apart.");
                // Dispatch looks at it again right before the work, on the game's thread.
                ExpectedWorld.Id = request.World;
                await CheckWorld(request.World).ConfigureAwait(false);
            }
            var result = await handler(request, ct).ConfigureAwait(false);
            return JsonRpcResponse.Ok(request.Id, result);
        }
        catch (RpcException ex)
        {
            return JsonRpcResponse.Fail(request.Id, ex.Code, ex.Message);
        }
        catch (JsonException ex)
        {
            return JsonRpcResponse.Fail(request.Id, ErrorCodes.InvalidParams, $"Invalid params: {ex.Message}");
        }
        catch (Exception ex)
        {
            Log?.Invoke($"RPC {request.Method} failed: {ex}");
            return JsonRpcResponse.Fail(request.Id, ErrorCodes.InternalError, $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    private static async Task Reply(HttpListenerContext ctx, int status, JsonRpcResponse response)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(response, Json.Options);
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json";
        ctx.Response.ContentLength64 = bytes.Length;
        await ctx.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        ctx.Response.Close();
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener?.Stop(); } catch (ObjectDisposedException) { }
        try { _listener?.Close(); } catch (ObjectDisposedException) { }
        _listener = null;
    }
}
