using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using SE2.TestFramework.Client;
using SE2.TestFramework.Mcp;
using Xunit;

namespace SE2.TestFramework.Protocol.Tests;

/// <summary>A stand-in for the agent in the game: records what it is asked, and answers with empty results.</summary>
internal sealed class FakeAgent : IDisposable
{
    private readonly HttpListener _listener;
    public readonly ConcurrentQueue<(string? Auth, string Method, string Params)> Seen = new();
    /// <summary>Null: the default answer.</summary>
    public volatile Func<JsonRpcRequest, JsonRpcResponse?>? Respond;

    public int Port { get; }
    public string Token { get; } = "token-" + Guid.NewGuid().ToString("N");

    public FakeAgent()
    {
        // Another test can take the free port first: try the next one.
        for (int tries = 1; ; tries++)
        {
            Port = ClientTests.FreePort();
            _listener = new HttpListener();
            _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
            try { _listener.Start(); break; }
            catch (HttpListenerException) when (tries < 20) { }
        }
        _ = Task.Run(Serve);
    }

    /// <summary>With this test's own process as the game: it runs, and nothing may ever close it.</summary>
    public EndpointInfo Endpoint => new() { Port = Port, Token = Token, Pid = Environment.ProcessId, StartedAt = DateTimeOffset.UtcNow };

    private async Task Serve()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); }
            catch { return; }
            using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
            var req = JsonSerializer.Deserialize<JsonRpcRequest>(await reader.ReadToEndAsync(), Json.Options)!;
            Seen.Enqueue((ctx.Request.Headers["Authorization"], req.Method, req.Params?.GetRawText() ?? ""));
            JsonRpcResponse answer = Respond?.Invoke(req) ?? JsonRpcResponse.Ok(req.Id,
                req.Method is Methods.PluginsList or Methods.BlueprintsList ? Array.Empty<object>() : new { });
            ctx.Response.ContentType = "application/json";
            try
            {
                await ctx.Response.OutputStream.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(answer, Json.Options));
                ctx.Response.Close();
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException) { } // a cancelled call: the next one still wants its answer
        }
    }

    public void Dispose() => _listener.Close();
}

/// <summary>The built se2test-mcp as a child process, talking to a <see cref="FakeAgent"/>.</summary>
public sealed class McpFixture : IAsyncLifetime
{
    public static string ServerDll => typeof(GameSession).Assembly.Location;

    internal FakeAgent Agent { get; } = new();
    internal string Folder { get; } = Directory.CreateTempSubdirectory("se2t-mcp-").FullName;
    internal string EndpointPath => Path.Combine(Folder, "agent.json");
    internal McpClient Client { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        EndpointFile.Write(Agent.Endpoint, EndpointPath);
        Client = await McpClient.CreateAsync(new StdioClientTransport(new StdioClientTransportOptions
        {
            Command = "dotnet",
            Arguments = [ServerDll, "--endpoint", EndpointPath],
            // No agent to launch in there: whatever goes wrong, a test can't start the game.
            EnvironmentVariables = new Dictionary<string, string?> { [GameLauncher.AgentDirVariable] = Folder },
        }));
    }

    public async Task DisposeAsync()
    {
        await Client.DisposeAsync();
        Agent.Dispose();
        Directory.Delete(Folder, recursive: true);
    }
}

/// <summary>The MCP server from the outside: a real process over stdio.</summary>
public sealed class McpTests : IClassFixture<McpFixture>, IDisposable
{
    private readonly McpFixture _server;
    private FakeAgent Agent => _server.Agent;

    public McpTests(McpFixture server)
    {
        _server = server;
        Agent.Seen.Clear();
    }

    public void Dispose()
    {
        Agent.Respond = null;
        EndpointFile.Write(Agent.Endpoint, _server.EndpointPath);
    }

    private Task<CallToolResult> Call(string tool, string args = "{}") =>
        _server.Client.CallToolAsync(tool, JsonSerializer.Deserialize<Dictionary<string, object?>>(args)).AsTask();

    private static string TextOf(CallToolResult r) => Assert.Single(r.Content.OfType<TextContentBlock>()).Text;

    private async Task<JsonElement> Ok(string tool, string args = "{}")
    {
        CallToolResult r = await Call(tool, args);
        Assert.False(r.IsError == true, TextOf(r));
        return JsonDocument.Parse(TextOf(r)).RootElement;
    }

    /// <summary>The error's text. Never with the token or a stack trace.</summary>
    private async Task<string> Error(string tool, string args = "{}")
    {
        CallToolResult r = await Call(tool, args);
        string text = TextOf(r);
        Assert.True(r.IsError == true, text);
        Assert.DoesNotContain(Agent.Token, text);
        Assert.DoesNotContain("   at ", text);
        Assert.DoesNotContain("(Parameter", text);
        return text;
    }

    // ---- the tools themselves ----

    [Fact]
    public async Task Handshake_and_tool_list()
    {
        Assert.Equal("se2", _server.Client.ServerInfo?.Name);
        Assert.Contains("game_status", _server.Client.ServerInstructions ?? "");

        var tools = (await _server.Client.ListToolsAsync()).Select(t => t.ProtocolTool).ToList();
        Assert.Equal(tools.Count, tools.Select(t => t.Name).Distinct().Count());
        Assert.All(tools, t =>
        {
            Assert.Matches("^[a-z]+(_[a-z]+)*$", t.Name);
            Assert.NotEmpty(t.Description ?? "");
            foreach (var (name, schema) in Parameters(t))
            {
                Assert.True(schema.TryGetProperty("description", out var d) && d.GetString()!.Length > 0, $"{t.Name}.{name} has no description");
                Assert.True(name != "force" || t.Name == "player_respawn", $"{t.Name} offers force");
                Assert.DoesNotContain("crash", name, StringComparison.OrdinalIgnoreCase);
            }
        });
        // What every session pays for the tools.
        Assert.InRange(JsonSerializer.Serialize(tools, ModelContextProtocol.McpJsonUtilities.DefaultOptions).Length, 1000, 30_000);
    }

    [Fact]
    public async Task Hints_say_what_a_tool_may_change()
    {
        var hints = (await _server.Client.ListToolsAsync()).ToDictionary(t => t.Name, t => t.ProtocolTool.Annotations!);
        string[] destructive = ["block_health", "block_remove", "character_kill", "game_close", "grid_delete", "inventory_change", "player_respawn", "plugin_call", "world_unload"];
        Assert.Equal(destructive, hints.Where(h => h.Value.DestructiveHint == true).Select(h => h.Key).Order(StringComparer.Ordinal));
        Assert.All(hints, h => Assert.True(h.Value.ReadOnlyHint == true || h.Value.DestructiveHint != null, $"{h.Key} doesn't say whether it is destructive"));
        Assert.All(hints, h => Assert.False(h.Value.OpenWorldHint));
        foreach (string name in new[] { "game_status", "catalog", "entities_query", "wait_until", "errors_get", "env_ray", "plugins_list", "plugin_patches" })
            Assert.True(hints[name].ReadOnlyHint, name);
    }

    private static IEnumerable<(string Name, JsonElement Schema)> Parameters(Tool tool) =>
        tool.InputSchema.TryGetProperty("properties", out var p) ? p.EnumerateObject().Select(x => (x.Name, x.Value)) : [];

    // ---- what goes to the agent ----

    /// <summary>Tool, arguments, and the calls the agent gets: method, a space, params.</summary>
    public static TheoryData<string, string, string[]> Calls => new()
    {
        { "game_status", "{}", ["agent.ping ", "world.state "] },
        { "catalog", """{"kind":"saves"}""", ["world.list "] },
        { "catalog", """{"kind":"scenarios"}""", ["world.list "] },
        { "catalog", """{"kind":"blueprints"}""", ["blueprints.list "] },
        { "catalog", """{"kind":"mods"}""", ["mods.list "] },
        { "catalog", """{"kind":"blocks","contains":"thrust","limit":5}""", ["""blocks.types {"nameContains":"thrust","limit":5}"""] },
        { "catalog", """{"kind":"items"}""", ["""items.types {"limit":50}"""] },
        { "world_load", """{"scenario":"EmptyWorld","mode":"creative","mods":[]}""", ["""world.create {"scenario":"EmptyWorld","mode":"creative","mods":[]}"""] },
        { "world_load", """{"save":"My Save"}""", ["""world.load {"save":"My Save"}"""] },
        { "world_mode", "{}", ["""world.mode {"force":false}"""] },
        { "world_mode", """{"mode":"survival"}""", ["""world.mode {"mode":"survival","force":false}"""] },
        { "world_unload", "{}", ["""world.unload {"force":false}"""] },
        { "sim", "{}", ["sim.state "] },
        { "sim", """{"action":"pause"}""", ["sim.pause "] },
        { "sim", """{"action":"resume"}""", ["sim.resume "] },
        { "sim", """{"action":"step","frames":60}""", ["""sim.step {"frames":60}"""] },
        { "wait_until", """{"condition":"near","entity":"player:local","point":"0,120,0","radius":5,"timeoutSeconds":2}""",
            ["""wait.until {"condition":{"kind":"near","entity":"player:local","point":{"x":0,"y":120,"z":0},"radius":5},"timeoutMs":2000}"""] },
        { "wait_until", """{"condition":"slow","entity":"45:1","speed":0.5}""",
            ["""wait.until {"condition":{"kind":"slow","entity":"id:45:1","maxSpeed":0.5},"timeoutMs":10000}"""] },
        { "entities_query", """{"type":"grid","near":"1, -2.5, 3","radius":500}""",
            ["""entities.query {"typeContains":"grid","near":{"x":1,"y":-2.5,"z":3},"radius":500,"limit":50,"includeComponents":false,"includeChildren":false}"""] },
        { "entity_get", """{"selector":"Blue Ship"}""", ["""entities.get {"selector":"name:Blue Ship","includeComponents":false}"""] },
        { "grid_spawn", """{"blueprint":"Rover","position":"0,100,0","name":"A"}""", ["""grids.spawn {"blueprint":"Rover","position":{"x":0,"y":100,"z":0},"name":"A"}"""] },
        { "grid_spawn", """{"block":"Lamp","position":"0,100,0","name":"A"}""", ["""grids.create {"block":"Lamp","position":{"x":0,"y":100,"z":0},"name":"A","static":false}"""] },
        { "grid_delete", """{"grid":"name:A"}""", ["""entities.delete {"selector":"name:A","includeComponents":false}"""] },
        { "blueprint_create", """{"grid":"name:A","name":"B"}""", ["""blueprints.create {"selector":"name:A","name":"B"}"""] },
        { "player_get", "{}", ["player.get "] },
        { "player_teleport", """{"position":"1,2,3","offset":"0,10,0"}""", ["""player.teleport {"position":{"x":1,"y":12,"z":3}}"""] },
        { "player_teleport", """{"entity":"name:A","offset":"0,20,0"}""", ["""player.teleport {"to":"name:A","offset":{"x":0,"y":20,"z":0}}"""] },
        { "player_seat", """{"action":"sit","block":"name:A","name":"Cockpit"}""", ["""player.sit {"grid":"name:A","name":"Cockpit"}"""] },
        { "player_seat", """{"action":"stand"}""", ["player.stand "] },
        { "player_respawn", """{"position":"0,100,0","force":true}""", ["""player.respawn {"position":{"x":0,"y":100,"z":0},"force":true}"""] },
        { "character_get", "{}", ["character.get {}"] },
        { "character_set", """{"health":50,"jetpack":true}""", ["""character.set {"health":50}""", """character.jetpack {"on":true}"""] },
        { "character_set", """{"character":"9:1","jetpack":false}""", ["""character.jetpack {"character":"id:9:1","on":false}"""] },
        { "character_kill", """{"character":"player:local"}""", ["""character.kill {"character":"player:local"}"""] },
        { "blocks_list", """{"grid":"name:A","type":"Reactor"}""", ["""blocks.list {"grid":"name:A","typeContains":"Reactor","limit":50}"""] },
        { "block_get", """{"block":"45:1"}""", ["""blocks.get {"block":"id:45:1"}"""] },
        { "block_set", """{"block":"name:A","cell":"0,2,-1","on":false,"rename":"R","settings":{"C.Mode":"Discharge","C.Max":0.5}}""",
            ["""blocks.set {"enabled":false,"customName":"R","settings":{"C.Mode":"Discharge","C.Max":0.5},"grid":"name:A","cell":[0,2,-1]}"""] },
        { "block_place", """{"grid":"name:A","type":"Armor","cell":"0,2,0","forward":"up"}""",
            ["""blocks.place {"grid":"name:A","type":"Armor","cell":[0,2,0],"forward":"up","skipChecks":false}"""] },
        { "block_remove", """{"block":"id:45:1"}""", ["""blocks.remove {"block":"id:45:1"}"""] },
        { "block_health", """{"action":"damage","block":"45:1","fraction":0.5}""", ["""blocks.damage {"fraction":0.5,"block":"id:45:1"}"""] },
        { "block_health", """{"action":"damage","block":"45:1","amount":100}""", ["""blocks.damage {"amount":100,"block":"id:45:1"}"""] },
        { "block_health", """{"action":"repair","block":"45:1"}""", ["""blocks.repair {"block":"id:45:1"}"""] },
        { "inventory_get", """{"target":"player:local","index":0}""", ["""inventory.get {"entity":"player:local","index":0}"""] },
        { "inventory_change", """{"action":"add","target":"player:local","item":"Ore","amount":10}""",
            ["""inventory.add {"target":{"entity":"player:local"},"item":"Ore","amount":10,"allOrNothing":false}"""] },
        { "inventory_change", """{"action":"remove","target":"player:local","item":"Ore","all":true}""",
            ["""inventory.remove {"target":{"entity":"player:local"},"item":"Ore","everything":false,"allOrNothing":false}"""] },
        { "inventory_change", """{"action":"remove","target":"player:local","everything":true}""",
            ["""inventory.remove {"target":{"entity":"player:local"},"everything":true,"allOrNothing":false}"""] },
        { "inventory_change", """{"action":"move","target":"player:local","item":"Ore","amount":2,"to":"name:A","toName":"Cargo","toIndex":1}""",
            ["""inventory.move {"from":{"entity":"player:local"},"to":{"index":1,"grid":"name:A","name":"Cargo"},"item":"Ore","amount":2,"conveyors":false,"allOrNothing":false}"""] },
        { "ship_get", """{"grid":"name:A"}""", ["""ship.state {"grid":"name:A"}"""] },
        { "ship_control", """{"grid":"name:A","forward":1,"yaw":0.5,"ticks":120}""",
            ["""ship.control {"grid":"name:A","move":{"x":0,"y":0,"z":-1},"rotate":{"pitch":0,"yaw":0.5,"roll":0},"ticks":120}"""] },
        { "ship_stop", """{"grid":"name:A"}""", ["""ship.stop {"grid":"name:A"}"""] },
        { "grid_velocity", """{"grid":"name:A","linear":"0,0,-20"}""", ["""grids.velocity {"grid":"name:A","linear":{"x":0,"y":0,"z":-20}}"""] },
        { "grid_switch", """{"grid":"name:A","what":"power"}""", ["""grids.power {"grid":"name:A"}"""] },
        { "grid_switch", """{"grid":"name:A","what":"dampeners","on":true}""", ["""ship.dampeners {"grid":"name:A","on":true}"""] },
        { "grid_switch", """{"grid":"name:A","what":"static","on":false}""", ["""grids.static {"grid":"name:A","static":false}"""] },
        { "env_get", """{"kind":"gravity","point":"1,2,3"}""", ["""env.gravity {"point":{"x":1,"y":2,"z":3}}"""] },
        { "env_get", """{"kind":"surface"}""", ["env.surface {}"] },
        { "env_get", """{"kind":"air","entity":"name:A"}""", ["""env.air {"entity":"name:A"}"""] },
        { "env_get", """{"kind":"planets"}""", ["env.planets "] },
        { "env_ray", """{"direction":"0,-1,0","length":500,"ignore":["name:A"]}""",
            ["""env.raycast {"direction":{"x":0,"y":-1,"z":0},"length":500,"ignore":["name:A"]}"""] },
        { "mark", """{"label":"before"}""", ["""log.mark {"label":"before"}""", "events.mark "] },
        { "events_read", """{"type":"block","since":7}""", ["""events.read {"since":7,"type":"block","limit":50}"""] },
        { "events_wait", """{"type":"block.destroyed","since":7,"timeoutSeconds":0.5}""", ["""events.wait {"type":"block.destroyed","since":7,"timeoutMs":500}"""] },
        { "log_read", """{"since":7,"source":"plugin","contains":"x"}""", ["""log.read {"since":7,"limit":50,"contains":"x","source":"plugin"}"""] },
        { "errors_get", """{"since":7}""", ["""errors.since {"since":7,"includeThrown":false}"""] },
        { "screenshot", """{"path":"C:\\none\\a.png","hideUi":true}""", ["""screenshot {"path":"C:\\none\\a.png","hideUi":true}"""] },
        { "plugins_list", "{}", ["plugins.list "] },
        { "plugin_patches", "{}", ["""plugins.patches {"conflictsOnly":false}"""] },
        { "plugin_patches", """{"plugin":"My","conflictsOnly":true,"limit":5}""", ["""plugins.patches {"plugin":"My","conflictsOnly":true}"""] },
        { "record", "{}", ["record.state "] },
        { "record", """{"action":"start","name":"fly"}""", ["""record.start {"name":"fly","includeStatus":false,"discard":false}"""] },
        { "record", """{"action":"stop"}""", ["""record.stop {"notKept":true}"""] },
        { "record_export", """{"className":"FlyTests"}""", ["record.get "] },
        { "plugin_call", """{"method":"sample.set","args":{"speed":5,"names":["a"]}}""", ["""sample.set {"speed":5,"names":["a"]}"""] },
        { "plugin_call", """{"method":"sample.get"}""", ["sample.get "] },
    };

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task Tool_calls_the_agent(string tool, string args, string[] expected)
    {
        if (tool == "screenshot")
            Agent.Respond = r => JsonRpcResponse.Ok(r.Id, new ScreenshotResult { Path = Path.Combine(_server.Folder, "none.png") });
        CallToolResult r = await Call(tool, args);
        Assert.False(r.IsError == true, TextOf(r));
        // First whose world it is, for the tools that change something.
        if (Guarded(tool, args))
            expected = ["world.state ", .. expected];
        Assert.Equal(expected.Select(Canonical), Agent.Seen.Select(s => Canonical($"{s.Method} {s.Params}")));
        Assert.All(Agent.Seen, s => Assert.Equal($"Bearer {Agent.Token}", s.Auth));
    }

    [Fact]
    public async Task Patches_say_when_there_are_more()
    {
        Agent.Respond = r => JsonRpcResponse.Ok(r.Id, new PatchesResult { Conflicts = 1, Methods = [new PatchedMethod { Target = "T.A()", Conflict = new PatchConflict { Severity = "high" } }, new PatchedMethod { Target = "T.B()" }] });
        JsonElement all = await Ok("plugin_patches"), one = await Ok("plugin_patches", """{"limit":1}""");
        Assert.False(all.TryGetProperty("more", out _));
        Assert.Equal("high", Assert.Single(one.GetProperty("methods").EnumerateArray()).GetProperty("conflict").GetProperty("severity").GetString());
        Assert.Contains("1 of 2", one.GetProperty("more").GetString());
    }

    private static bool Guarded(string tool, string args) => ToolCatalog.ChangesWorld.TryGetValue(tool, out var changes)
        && changes.Applies(JsonDocument.Parse(args).RootElement.EnumerateObject().Select(p => p.Name));

    // ---- a world the user opened ----

    /// <summary>Tools that change something, but also work in a world the user opened, each with its reason.</summary>
    private static readonly string[] Exempt =
    [
        "blueprint_create", // only reads the world
        "game_close", // refuses by itself
        "game_launch", // refused while the game runs
        "mark", // the framework's own log
        "record", "record_export", // the framework's own calls, and a new file
        "screenshot", // a picture file
        "sim", // pausing loses nothing
        "world_load", "world_mode", "world_unload", // the agent refuses
    ];

    [Fact]
    public async Task Every_tool_that_changes_something_is_guarded_or_exempt()
    {
        var changing = (await _server.Client.ListToolsAsync()).Where(t => t.ProtocolTool.Annotations!.ReadOnlyHint != true).Select(t => t.Name);
        Assert.Equal(changing.Order(StringComparer.Ordinal), ToolCatalog.ChangesWorld.Keys.Concat(Exempt).Order(StringComparer.Ordinal));
    }

    private void WorldIs(WorldStateResult world) =>
        Agent.Respond = r => r.Method switch
        {
            Methods.WorldState => JsonRpcResponse.Ok(r.Id, world),
            Methods.Screenshot => JsonRpcResponse.Ok(r.Id, new ScreenshotResult { Path = Path.Combine(_server.Folder, "none.png") }),
            _ => null,
        };

    [Fact]
    public async Task In_the_users_own_world_only_reading_works()
    {
        WorldIs(new WorldStateResult { State = "loaded", LoadedByAgent = false });
        foreach (var row in Calls)
        {
            var (tool, args) = ((string)row[0], (string)row[1]);
            Agent.Seen.Clear();
            if (Guarded(tool, args))
            {
                string error = await Error(tool, args);
                Assert.Contains("the user opened this world", error);
                Assert.Contains("--allow-own-world", error);
                Assert.Equal(Methods.WorldState, Assert.Single(Agent.Seen).Method);
            }
            else
            {
                CallToolResult r = await Call(tool, args);
                Assert.False(r.IsError == true, $"{tool} {args}: {TextOf(r)}");
            }
        }
    }

    [Theory]
    [InlineData("menu", false)]
    [InlineData("loaded", true)]
    public async Task Without_a_world_of_the_users_tools_may_change_things(string state, bool byAgent)
    {
        WorldIs(new WorldStateResult { State = state, LoadedByAgent = byAgent });
        await Ok("grid_delete", """{"grid":"name:A"}""");
        Assert.Contains(Agent.Seen, s => s.Method == Methods.EntitiesDelete);
    }

    [Fact]
    public async Task Nothing_changes_when_the_world_state_cannot_be_read()
    {
        Agent.Respond = r => r.Method == Methods.WorldState ? JsonRpcResponse.Fail(r.Id, ErrorCodes.InternalError, "broken") : null;
        Assert.Contains("doesn't say whose world is open: broken", await Error("grid_delete", """{"grid":"name:A"}"""));
        Assert.DoesNotContain(Agent.Seen, s => s.Method == Methods.EntitiesDelete);
    }

    [Fact]
    public async Task Allow_own_world_switches_the_guard_off()
    {
        WorldIs(new WorldStateResult { State = "loaded", LoadedByAgent = false });
        await using McpClient client = await McpClient.CreateAsync(new StdioClientTransport(new StdioClientTransportOptions
        {
            Command = "dotnet",
            Arguments = [McpFixture.ServerDll, "--allow-own-world", "--endpoint", _server.EndpointPath],
            EnvironmentVariables = new Dictionary<string, string?> { [GameLauncher.AgentDirVariable] = _server.Folder },
        }));
        CallToolResult r = await client.CallToolAsync("grid_delete", new Dictionary<string, object?> { ["grid"] = "name:A" });
        Assert.False(r.IsError == true, TextOf(r));
        Assert.Contains(Agent.Seen, s => s.Method == Methods.EntitiesDelete);
    }

    /// <summary>The order of a JSON object's properties doesn't matter.</summary>
    private static string Canonical(string call)
    {
        int space = call.IndexOf(' ');
        string json = call[(space + 1)..];
        return json.Length == 0 ? call : call[..(space + 1)] + Sorted(JsonNode.Parse(json))!.ToJsonString();

        static JsonNode? Sorted(JsonNode? node) => node switch
        {
            JsonObject o => new JsonObject(o.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, Sorted(p.Value)))),
            JsonArray a => new JsonArray([.. a.Select(Sorted)]),
            _ => node?.DeepClone(),
        };
    }

    /// <summary>Agent methods not in the test above, each with its reason.</summary>
    private static readonly string[] LeftOut = [Methods.ModsCheck]; // mod_check makes many calls: see ModCheckTests

    [Fact]
    public async Task Every_agent_method_has_a_tool()
    {
        var methods = typeof(Methods).GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (string)f.GetRawConstantValue()!).ToList();
        var rows = Calls.Select(row => (Tool: (string)row[0], Methods: ((string[])row[2]).Select(c => c.Split(' ')[0]).Where(m => !m.StartsWith("sample.")).ToList())).ToList();

        // Reached for real, by the test above.
        Assert.Equal(methods.Order(), rows.SelectMany(r => r.Methods).Concat(LeftOut).Distinct().Order());
        foreach (var (tool, called) in rows)
            Assert.All(called, m => Assert.Equal(tool, ToolCatalog.ToolOfMethod[m]));

        // docs/mcp.md and README.md say how many there are.
        Assert.Equal(48, (await _server.Client.ListToolsAsync()).Count);
        // And every tool is in that test, but for the two that start and close the game, and mod_check.
        Assert.Equal((await _server.Client.ListToolsAsync()).Select(t => t.Name).Except(["game_launch", "game_close", "mod_check"]).Order(), rows.Select(r => r.Tool).Distinct().Order());
    }

    // ---- results ----

    [Fact]
    public async Task Lists_say_when_there_is_more()
    {
        Agent.Respond = r => JsonRpcResponse.Ok(r.Id, r.Method switch
        {
            Methods.EntitiesQuery => new EntitiesQueryResult { Entities = [new EntityInfo { Id = "1:1", Position = new Vec3(1, 2, 3) }], TotalMatched = 70 },
            Methods.WorldList => new WorldListResult { Saves = [.. Enumerable.Range(0, 60).Select(i => new WorldInfo { Name = $"Save {i}" })] },
            _ => new ErrorsSinceResult { Errors = [.. Enumerable.Range(1, 30).Select(i => new ErrorEntry { Seq = i, Message = "boom" })], Mark = 99 },
        });

        JsonElement entities = await Ok("entities_query");
        Assert.StartsWith("Showing 1 of 70.", entities.GetProperty("more").GetString());
        Assert.Equal(2, entities.GetProperty("entities")[0].GetProperty("position").GetProperty("y").GetDouble());
        Assert.False(entities.GetProperty("entities")[0].TryGetProperty("displayName", out _)); // no nulls

        JsonElement saves = await Ok("catalog", """{"kind":"saves"}""");
        Assert.Equal((50, 60), (saves.GetProperty("entries").GetArrayLength(), saves.GetProperty("total").GetInt32()));
        saves = await Ok("catalog", """{"kind":"saves","contains":"SAVE 5"}""");
        Assert.Equal(11, saves.GetProperty("entries").GetArrayLength());
        Assert.False(saves.TryGetProperty("more", out _));

        JsonElement errors = await Ok("errors_get");
        Assert.Equal(20, errors.GetProperty("errors").GetArrayLength());
        Assert.Contains("since: 20", errors.GetProperty("more").GetString());
    }

    [Theory]
    [InlineData("a.jpg", 5, "image/jpeg")]
    [InlineData("b.png", 5, "image/png")]
    [InlineData("c.png", 4_500_000, null)]
    public async Task Screenshot_is_an_image_unless_it_is_too_large(string name, int size, string? type)
    {
        string file = Path.Combine(_server.Folder, name);
        byte[] picture = new byte[size];
        picture[0] = 42;
        File.WriteAllBytes(file, picture);
        Agent.Respond = r => JsonRpcResponse.Ok(r.Id, new ScreenshotResult { Path = file, Size = size });

        CallToolResult r = await Call("screenshot");

        Assert.EndsWith(".jpg", JsonDocument.Parse(Assert.Single(Agent.Seen).Params).RootElement.GetProperty("path").GetString());
        JsonElement text = JsonDocument.Parse(TextOf(r)).RootElement;
        Assert.Equal(file, text.GetProperty("path").GetString());
        if (type == null)
        {
            Assert.Single(r.Content);
            Assert.Contains("too large", text.GetProperty("note").GetString());
            return;
        }
        var image = Assert.Single(r.Content.OfType<ImageContentBlock>());
        Assert.Equal(type, image.MimeType);
        Assert.Equal(picture, image.DecodedData.ToArray());
    }

    [Fact]
    public async Task Plugin_results_come_back_as_they_are()
    {
        Agent.Respond = r => JsonRpcResponse.Ok(r.Id, new { Speed = 5 });
        Assert.Equal("""{"speed":5}""", (await Ok("plugin_call", """{"method":"sample.get"}""")).GetRawText());
        Agent.Respond = r => r.Method == Methods.WorldState ? null : JsonRpcResponse.Ok(r.Id, null);
        Assert.Equal("ok", TextOf(await Call("plugin_call", """{"method":"sample.do"}""")));
    }

    // ---- errors ----

    [Theory]
    [InlineData("entity_get", "{}", "entity_get needs 'selector'.")]
    [InlineData("entity_get", """{"selector":null}""", "needs 'selector'")]
    [InlineData("entity_get", """{"selector":"id:x"}""", "'x' is not an entity id")]
    [InlineData("world_unload", """{"force":true}""", "no parameter 'force'")]
    [InlineData("world_mode", """{"mode":"survival","force":true}""", "no parameter 'force'")]
    [InlineData("world_mode", """{"mode":"god"}""", "one of: creative, survival")]
    [InlineData("world_load", "{}", "Give either a scenario or a save")]
    [InlineData("world_load", """{"scenario":"EmptyWorld","name":"T"}""", "no parameter 'name'")]
    [InlineData("entities_query", """{"selector":"name:A","type":"grid"}""", "not both")]
    [InlineData("entities_query", """{"selector":"name:A","near":"1,2,3","radius":5}""", "not both")]
    [InlineData("sim", """{"action":"step","frames":3601}""", "1 to 3600")]
    [InlineData("sim", """{"action":"step","frames":1.5}""", "frames must be a whole number")]
    [InlineData("sim", """{"action":"step","frames":99999999999}""", "a number is too large")]
    [InlineData("grid_spawn", """{"blueprint":"A","position":"1,2"}""", "position must be three numbers")]
    [InlineData("grid_spawn", """{"blueprint":"A","position":[1,2,3]}""", "position must be text")]
    [InlineData("grid_spawn", """{"blueprint":"A","position":"1,2,NaN"}""", "finite")]
    [InlineData("block_get", """{"block":"name:A"}""", "add cell or name")]
    [InlineData("block_get", """{"block":"name:A","cell":"1,2"}""", "Expected a cell")]
    [InlineData("block_health", """{"action":"damage","block":"4:1","fraction":2}""", "fraction must be")]
    [InlineData("inventory_change", """{"action":"remove","target":"player:local","item":"Ore"}""", "Give either amount, or all")]
    [InlineData("character_set", """{"health":0}""", "character_kill kills")]
    [InlineData("events_wait", """{"type":"explosion"}""", "Unknown event type")]
    [InlineData("entities_query", """{"limit":0}""", "limit must be")]
    [InlineData("plugin_call", """{"method":"world.unload","args":{"force":true}}""", "not a plugin's method")]
    [InlineData("game_close", "{}", "did not start the running game")]
    [InlineData("game_launch", "{}", "already runs")]
    [InlineData("game_launch", """{"scenario":"A","world":"B"}""", "not both")]
    [InlineData("game_launch", """{"scenario":"-CrashReports"}""", "not a world's name")]
    [InlineData("game_launch", """{"mods":["MyMod"]}""", "not a full path")]
    [InlineData("mod_check", """{"folder":"MyMod"}""", "not a full path")]
    [InlineData("grid_spawn", """{"position":"0,0,0"}""", "a blueprint or a block")]
    public async Task Bad_calls_are_refused_before_they_reach_the_agent(string tool, string args, string message)
    {
        Assert.Contains(message, await Error(tool, args));
        Assert.DoesNotContain(Agent.Seen, s => s.Method != Methods.WorldState); // the guard's question
    }

    [Theory]
    [InlineData("player_get", ErrorCodes.NoWorldLoaded, "No world loaded.", "No world loaded. Load one with world_load.")]
    [InlineData("world_load", ErrorCodes.InvalidParams, "A world is already loaded: call world.unload first.", "call world_unload first.")]
    [InlineData("player_get", ErrorCodes.NotFound, "No such entity.", "look it up again")]
    [InlineData("player_get", ErrorCodes.EngineTimeout, "Too slow.", "check game_status and sim")]
    [InlineData("player_get", ErrorCodes.MethodNotFound, "Unknown method.", "older than this server")]
    [InlineData("plugin_call", ErrorCodes.PluginMethodFailed, "sample.x threw System.Exception: boom\r\n   at Sample.X(Int32 a) in C:\\x.cs:line 5\r\n   at Y.Z()", "boom errors_get")]
    [InlineData("world_unload", ErrorCodes.InvalidParams, "(it is the player's own). Pass force to do it anyway.", "se2test world unload --force")]
    [InlineData("world_mode", ErrorCodes.InvalidParams, "(it is the player's own). Pass force to change it anyway.", "The user can do it with: se2test world mode")]
    public async Task Agent_errors_say_what_to_do_next(string tool, int code, string message, string expected)
    {
        Agent.Respond = r => tool == "plugin_call" && r.Method == Methods.WorldState ? null : JsonRpcResponse.Fail(r.Id, code, message);
        string args = tool switch { "plugin_call" => """{"method":"sample.x"}""", "world_load" => """{"save":"A"}""", _ => "{}" };
        string error = await Error(tool, args);
        Assert.Contains(expected, error);
        Assert.DoesNotContain("Pass force", error);
    }

    // ---- the connection ----

    [Fact]
    public async Task A_restarted_game_is_found_again()
    {
        await Ok("player_get");
        using var restarted = new FakeAgent();
        EndpointFile.Write(restarted.Endpoint, _server.EndpointPath);

        await Ok("player_get");

        Assert.Single(Agent.Seen);
        Assert.Equal($"Bearer {restarted.Token}", Assert.Single(restarted.Seen).Auth);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Without_a_game_status_answers_and_the_rest_are_errors(bool staleFile)
    {
        File.Delete(_server.EndpointPath);
        if (staleFile)
            EndpointFile.Write(Agent.Endpoint with { Pid = int.MaxValue - 7 }, _server.EndpointPath);

        JsonElement status = await Ok("game_status");
        Assert.False(status.GetProperty("agentConnected").GetBoolean());
        // The game itself may happen to run on this PC.
        if (!status.GetProperty("gameRunning").GetBoolean())
            Assert.Contains("not running", status.GetProperty("message").GetString());
        foreach (string tool in new[] { "player_get", "errors_get", "game_close" })
            Assert.Contains("game_launch", await Error(tool));
        Assert.Empty(Agent.Seen);
    }

    [Fact]
    public async Task An_agent_that_does_not_answer_is_not_a_crash()
    {
        EndpointFile.Write(Agent.Endpoint with { Port = ClientTests.FreePort() }, _server.EndpointPath);

        Assert.Contains("check game_status", await Error("player_get"));
        JsonElement status = await Ok("game_status");
        Assert.True(status.GetProperty("gameRunning").GetBoolean());
        Assert.False(status.GetProperty("agentConnected").GetBoolean());
    }
}

/// <summary>What needs no shared server.</summary>
public class McpServerTests
{
    [Fact]
    public async Task Stdout_holds_only_the_protocol_and_the_server_ends_with_its_input()
    {
        var psi = new ProcessStartInfo("dotnet") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string a in new[] { McpFixture.ServerDll, "--endpoint", Path.Combine(Path.GetTempPath(), $"se2t-{Guid.NewGuid():N}.json") })
            psi.ArgumentList.Add(a);
        psi.Environment[GameLauncher.AgentDirVariable] = Path.GetTempPath();
        using var p = Process.Start(psi)!;
        Task<string> errors = p.StandardError.ReadToEndAsync();
        foreach (string message in new[]
        {
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""",
            """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
            """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"player_get","arguments":{}}}""",
        })
            await p.StandardInput.WriteLineAsync(message);

        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ids = new List<int>();
        while (ids.Count < 2)
            ids.Add(IdOf(await p.StandardOutput.ReadLineAsync(limit.Token)));
        p.StandardInput.Close();
        string rest = await p.StandardOutput.ReadToEndAsync(limit.Token);
        await p.WaitForExitAsync(limit.Token);

        Assert.Equal([1, 2], ids.Order());
        Assert.Equal("", rest);
        Assert.Equal(0, p.ExitCode);
        Assert.Contains("player_get: ", await errors); // logged there instead

        static int IdOf(string? line)
        {
            JsonElement message = JsonDocument.Parse(line!).RootElement;
            Assert.Equal("2.0", message.GetProperty("jsonrpc").GetString());
            return message.GetProperty("id").GetInt32();
        }
    }

    [Theory]
    [InlineData(null, null, "-Scenario", "EmptyWorld")]
    [InlineData("", " ", "-Scenario", "EmptyWorld")]
    [InlineData("Survival", null, "-Scenario", "Survival")]
    [InlineData(null, "My Save", "-World", "My Save")]
    public void Launch_always_boots_a_world_without_autosave(string? scenario, string? world, string option, string value)
    {
        List<string> args = GameLauncher.BuildArguments("run-game.ps1", GameSession.Options(null, scenario, world));

        Assert.Equal([option, value], args.SkipWhile(a => a != "run-game.ps1").Skip(1));
        // The script turns either one into the game's switch.
        string script = File.ReadAllText(Path.Combine(RepoAgentDir(), "run-game.ps1"));
        Assert.Contains($"if (${option[1..]}) {{ $argList += \"-noAutosave\";", script);
        Assert.Contains("if (-not $CrashReports) { $argList += \"-forceDisableCrashReporting\" }", script);
    }

    private static string RepoAgentDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (Path.Combine(dir.FullName, "src", "SE2.TestFramework.Agent") is var agent && Directory.Exists(agent))
                return agent;
        throw new DirectoryNotFoundException("The agent's folder");
    }

    [Fact]
    public async Task Only_a_game_process_is_ever_closed()
    {
        using var client = new Se2Client(new EndpointInfo { Port = 1, Pid = Environment.ProcessId });
        Assert.Null(GameProcess.Find(client.Endpoint));
        Assert.Equal(CloseResult.NotRunning, await GameProcess.CloseAsync(client));
    }
}
