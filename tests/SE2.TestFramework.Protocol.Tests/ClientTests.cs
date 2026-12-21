using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using SE2.TestFramework.Agent;
using SE2.TestFramework.Client;
using SE2.TestFramework.Protocol;
using Xunit;

namespace SE2.TestFramework.Protocol.Tests;

/// <summary>Client against a hand-rolled fake agent (HttpListener) - checks the wire format it sends.</summary>
public sealed class ClientTests : IDisposable
{
    private readonly HttpListener _listener;
    private readonly int _port;
    private readonly List<(string? Auth, JsonRpcRequest Request)> _seen = new();
    private Func<JsonRpcRequest, JsonRpcResponse> _respond = r => JsonRpcResponse.Fail(r.Id, ErrorCodes.MethodNotFound, "unset");

    public ClientTests()
    {
        // Another test can take the free port first: try the next one.
        for (int tries = 1; ; tries++)
        {
            _port = FreePort();
            _listener = new HttpListener();
            _listener.Prefixes.Add($"http://127.0.0.1:{_port}/");
            try { _listener.Start(); break; }
            catch (HttpListenerException) when (tries < 20) { }
        }
        _ = Task.Run(Serve);
    }

    private async Task Serve()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); }
            catch { return; }
            using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
            var req = JsonSerializer.Deserialize<JsonRpcRequest>(await reader.ReadToEndAsync(), Json.Options)!;
            lock (_seen) _seen.Add((ctx.Request.Headers["Authorization"], req));
            var bytes = JsonSerializer.SerializeToUtf8Bytes(_respond(req), Json.Options);
            ctx.Response.ContentType = "application/json";
            await ctx.Response.OutputStream.WriteAsync(bytes);
            ctx.Response.Close();
        }
    }

    private Se2Client NewClient() => new(new EndpointInfo { Port = _port, Token = "secret", Pid = Environment.ProcessId });

    [Fact]
    public async Task Ping_sends_bearer_token_and_parses_result()
    {
        _respond = r => JsonRpcResponse.Ok(r.Id, new PingResult { AgentVersion = "0.1.0", GameVersion = "1.2.3.4", WorldLoaded = true, ServerSession = true });
        using var client = NewClient();

        var ping = await client.PingAsync();

        Assert.True(ping.WorldLoaded);
        Assert.Equal("1.2.3.4", ping.GameVersion);
        var (auth, req) = Assert.Single(_seen);
        Assert.Equal("Bearer secret", auth);
        Assert.Equal(Methods.Ping, req.Method);
        Assert.Equal("2.0", req.JsonRpc);
    }

    [Fact]
    public async Task Query_and_teleport_send_typed_params()
    {
        _respond = r => r.Method switch
        {
            Methods.EntitiesQuery => JsonRpcResponse.Ok(r.Id, new EntitiesQueryResult { Session = "server", TotalMatched = 0 }),
            Methods.PlayerTeleport => JsonRpcResponse.Ok(r.Id, new TeleportResult { Ok = true, After = r.ParamsAs<TeleportParams>().Position }),
            _ => JsonRpcResponse.Fail(r.Id, ErrorCodes.MethodNotFound, "?"),
        };
        using var client = NewClient();

        var q = await client.QueryEntitiesAsync(new EntitiesQueryParams { TypeContains = "Grid", Limit = 3 });
        var t = await client.TeleportPlayerAsync(new Vec3(5, 6, 7));

        Assert.Equal("server", q.Session);
        Assert.Equal(new Vec3(5, 6, 7), t.After);
        Assert.Equal("Grid", _seen[0].Request.ParamsAs<EntitiesQueryParams>().TypeContains);
        Assert.Equal(3, _seen[0].Request.ParamsAs<EntitiesQueryParams>().Limit);
        Assert.NotEqual(_seen[0].Request.Id!.Value.GetInt64(), _seen[1].Request.Id!.Value.GetInt64());
    }

    [Fact]
    public async Task Rpc_error_becomes_Se2RpcException_with_code()
    {
        _respond = r => JsonRpcResponse.Fail(r.Id, ErrorCodes.NoWorldLoaded, "No world loaded.");
        using var client = NewClient();

        var ex = await Assert.ThrowsAsync<Se2RpcException>(() => client.TeleportPlayerAsync(new Vec3(0, 0, 0)));

        Assert.Equal(ErrorCodes.NoWorldLoaded, ex.Code);
        Assert.Contains("No world", ex.Message);
    }

    [Fact]
    public async Task Unreachable_agent_is_reported_cleanly()
    {
        using var client = new Se2Client(new EndpointInfo { Port = FreePort(), Token = "x" }, timeout: TimeSpan.FromSeconds(5));
        var ex = await Assert.ThrowsAsync<Se2RpcException>(() => client.PingAsync());
        Assert.Contains("Cannot reach agent", ex.Message);
    }

    [Fact]
    public void Stale_endpoint_file_is_rejected()
    {
        string path = Path.Combine(Path.GetTempPath(), $"se2tf-{Guid.NewGuid():N}.json");
        try
        {
            EndpointFile.Write(new EndpointInfo { Port = 1, Token = "t", Pid = int.MaxValue - 7 }, path);
            var ex = Assert.Throws<Se2RpcException>(() => Se2Client.FromEndpointFile(path));
            Assert.Contains("stale", ex.Message);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Endpoint_file_held_for_a_moment_is_still_read()
    {
        string path = Path.Combine(Path.GetTempPath(), $"se2tf-{Guid.NewGuid():N}.json");
        try
        {
            EndpointFile.Write(new EndpointInfo { Port = 1, Token = "t", Pid = 5 }, path);
            Task<EndpointInfo?> read;
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                read = Task.Run(() => EndpointFile.TryRead(path));
                await Task.Delay(100);
            }
            Assert.Equal(5, (await read)?.Pid);
        }
        finally { File.Delete(path); }
    }

    internal static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    public void Dispose()
    {
        _listener.Stop();
        _listener.Close();
    }
}

/// <summary>Client against the agent's real RpcServer (no game: handlers are test doubles).</summary>
public sealed class RpcServerTests : IDisposable
{
    private readonly RpcServer _server = new();

    public RpcServerTests()
    {
        _server.Register(Methods.Ping, (_, _) => Task.FromResult<object?>(new PingResult { AgentVersion = "test", WorldLoaded = false }));
        _server.Register(Methods.PlayerTeleport, (req, _) =>
        {
            var p = req.ParamsAs<TeleportParams>();
            if (p.Position!.Y < -1000)
                throw new RpcException(ErrorCodes.NotFound, "too deep");
            return Task.FromResult<object?>(new TeleportResult { Ok = true, Before = Vec3.Zero, After = p.Position });
        });
        _server.Register(Methods.EntitiesQuery, (_, _) => throw new InvalidOperationException("boom"));
        _server.Start(ClientTests.FreePort(), attempts: 100);
    }

    private Se2Client NewClient(string? token = null) =>
        new(new EndpointInfo { Port = _server.Port, Token = token ?? _server.Token, Pid = Environment.ProcessId });

    [Fact]
    public async Task End_to_end_ping_and_teleport()
    {
        using var client = NewClient();
        Assert.Equal("test", (await client.PingAsync()).AgentVersion);
        var t = await client.TeleportPlayerAsync(new Vec3(1, 2, 3));
        Assert.True(t.Ok);
        Assert.Equal(new Vec3(1, 2, 3), t.After);
    }

    [Fact]
    public async Task Handler_RpcException_maps_to_its_code()
    {
        using var client = NewClient();
        var ex = await Assert.ThrowsAsync<Se2RpcException>(() => client.TeleportPlayerAsync(new Vec3(0, -5000, 0)));
        Assert.Equal(ErrorCodes.NotFound, ex.Code);
    }

    [Fact]
    public async Task Handler_crash_maps_to_internal_error()
    {
        using var client = NewClient();
        var ex = await Assert.ThrowsAsync<Se2RpcException>(() => client.QueryEntitiesAsync());
        Assert.Equal(ErrorCodes.InternalError, ex.Code);
        Assert.Contains("boom", ex.Message);
    }

    [Fact]
    public async Task Wrong_token_is_unauthorized()
    {
        using var client = NewClient(token: "nope");
        var ex = await Assert.ThrowsAsync<Se2RpcException>(() => client.PingAsync());
        Assert.Equal(ErrorCodes.Unauthorized, ex.Code);
    }

    [Fact]
    public async Task Unknown_method_and_bad_json()
    {
        using var client = NewClient();
        var ex = await Assert.ThrowsAsync<Se2RpcException>(() => client.CallAsync<object>("nope.nothing", null));
        Assert.Equal(ErrorCodes.MethodNotFound, ex.Code);

        var parse = await _server.HandleAsync("{not json");
        Assert.Equal(ErrorCodes.ParseError, parse.Error!.Code);
        var invalid = await _server.HandleAsync("""{"jsonrpc":"1.0","method":"agent.ping"}""");
        Assert.Equal(ErrorCodes.InvalidRequest, invalid.Error!.Code);
    }

    [Fact]
    public void Next_port_is_used_when_the_first_is_taken()
    {
        using var second = new RpcServer();
        // Neighbouring ports are often busy too on a normal PC, so allow plenty.
        second.Start(_server.Port, attempts: 100);
        Assert.NotEqual(_server.Port, second.Port);
        Assert.InRange(second.Port, _server.Port + 1, _server.Port + 99);
    }

    public void Dispose() => _server.Dispose();
}
