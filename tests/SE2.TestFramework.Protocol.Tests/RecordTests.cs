using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using SE2.TestFramework.Agent;
using SE2.TestFramework.Cli;
using SE2.TestFramework.Client;
using SE2.TestFramework.Export;
using SE2.TestFramework.Mcp.Tools;
using SE2.TestFramework.Protocol;
using SE2.TestFramework.Sdk;
using Xunit;

namespace SE2.TestFramework.Protocol.Tests;

/// <summary>The recorder behind the agent's real RpcServer.</summary>
public sealed class RecorderTests : IDisposable
{
    private readonly List<RpcServer> _servers = new();

    public void Dispose() => _servers.ForEach(s => s.Dispose());

    private RpcServer Server(Recorder? recorder = null, bool listen = false)
    {
        var s = new RpcServer { Recorder = recorder ?? new Recorder() };
        _servers.Add(s);
        s.Register(Methods.RecordStart, (r, _) => Task.FromResult<object?>(s.Recorder.Start(r.Params?.Deserialize<RecordStartParams>(Json.Options) ?? new())));
        s.Register(Methods.RecordStop, (_, _) => Task.FromResult<object?>(s.Recorder.Stop()));
        s.Register(Methods.RecordState, (_, _) => Task.FromResult<object?>(s.Recorder.State()));
        s.Register(Methods.RecordGet, (_, _) => Task.FromResult<object?>(s.Recorder.Get()));
        s.Register(Methods.Ping, (_, _) => Task.FromResult<object?>(new PingResult()));
        s.Register(Methods.WorldState, (_, _) => Task.FromResult<object?>(new WorldStateResult()));
        s.Register("echo", (r, _) => Task.FromResult<object?>(r.Params));
        s.Register("fail", (_, _) => throw new RpcException(ErrorCodes.NotFound, "not there"));
        if (listen)
            s.Start(ClientTests.FreePort(), attempts: 100);
        return s;
    }

    private static Task<JsonRpcResponse> Send(RpcServer s, string method, object? p = null) =>
        s.HandleAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method, @params = p }));

    private static Se2Client Client(RpcServer s) => new(new EndpointInfo { Port = s.Port, Token = s.Token, Pid = Environment.ProcessId });

    [Fact]
    public async Task Keeps_order_parameters_results_errors_and_times()
    {
        RpcServer s = Server();
        await Send(s, "echo", new { n = 0 });
        s.Recorder.Start(new RecordStartParams { Name = " fly " });
        await Send(s, "echo", new { n = 1 });
        await Send(s, "fail");
        await Send(s, "no.such");
        Recording r = s.Recorder.Stop();
        await Send(s, "echo", new { n = 2 });

        Assert.Equal("fly", r.Name);
        Assert.NotNull(r.StoppedAt);
        Assert.Equal(["echo", "fail", "no.such"], r.Calls.Select(c => c.Method));
        Assert.Equal([1, 2, 3], r.Calls.Select(c => c.Seq));
        Assert.Equal("""{"n":1}""", r.Calls[0].Params!.Value.GetRawText());
        Assert.Equal("""{"n":1}""", r.Calls[0].Result!.Value.GetRawText());
        Assert.Null(r.Calls[0].Error);
        Assert.Equal((ErrorCodes.NotFound, "not there"), (r.Calls[1].Error!.Code, r.Calls[1].Error!.Message));
        Assert.Equal(ErrorCodes.MethodNotFound, r.Calls[2].Error!.Code);
        Assert.All(r.Calls, c => Assert.True(c.AtMs >= 0 && c.DurationMs >= 0));
        Assert.True(r.Calls[0].AtMs <= r.Calls[1].AtMs);
        Assert.Equal(3, s.Recorder.Get().Calls.Count);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 2)]
    public async Task Status_and_own_calls_are_left_out(bool includeStatus, int expected)
    {
        RpcServer s = Server(listen: true);
        using Se2Client client = Client(s);
        await client.StartRecordingAsync("quiet", includeStatus);
        await client.PingAsync();
        await client.GetWorldStateAsync();
        await client.GetRecordingStateAsync();
        await client.GetRecordingAsync();
        Assert.Equal(expected, (await client.StopRecordingAsync()).Calls.Count);
    }

    [Fact]
    public async Task One_at_a_time_and_the_error_names_it()
    {
        RpcServer s = Server(listen: true);
        using Se2Client client = Client(s);
        Assert.Equal(ErrorCodes.NotFound, (await Assert.ThrowsAsync<Se2RpcException>(() => client.StopRecordingAsync())).Code);
        Assert.Equal(ErrorCodes.NotFound, (await Assert.ThrowsAsync<Se2RpcException>(() => client.GetRecordingAsync())).Code);
        Assert.Null((await client.GetRecordingStateAsync()).Name);

        Assert.True((await client.StartRecordingAsync("first")).Running);
        var ex = await Assert.ThrowsAsync<Se2RpcException>(() => client.StartRecordingAsync("second"));
        Assert.Contains("'first'", ex.Message);
        await client.StopRecordingAsync();
        Assert.Contains("'first'", (await Assert.ThrowsAsync<Se2RpcException>(() => client.StopRecordingAsync())).Message);
        Assert.StartsWith("recording ", (await client.StartRecordingAsync()).Name);
    }

    [Fact]
    public async Task Never_has_the_token()
    {
        RpcServer s = Server(listen: true);
        using Se2Client client = Client(s);
        await client.StartRecordingAsync("secret", includeStatus: true);
        await client.PingAsync();
        await client.CallPluginAsync("echo", new { a = 1 });
        string text = JsonSerializer.Serialize(await client.StopRecordingAsync(), Json.Options);
        Assert.DoesNotContain(s.Token, text);
        Assert.DoesNotContain("Bearer", text);
    }

    [Fact]
    public async Task Memory_is_bounded_and_it_says_what_was_cut()
    {
        RpcServer s = Server(new Recorder(maxCalls: 4, maxBytesPerValue: 100, maxBytes: 150));
        s.Register("big", (_, _) => Task.FromResult<object?>(new string('x', 200)));
        s.Recorder.Start(new());
        await Send(s, "big");
        await Send(s, "echo", new { text = new string('y', 200) });
        await Send(s, "echo", new { text = new string('z', 60) }); // twice 71 bytes
        await Send(s, "echo", new { text = "no room left" });
        await Send(s, "echo");
        await Send(s, "echo");
        Recording r = s.Recorder.Get();
        Assert.Equal(4, r.Calls.Count);
        Assert.Equal(2, r.Dropped);
        Assert.Equal([false, true, false, true], r.Calls.Select(c => c.ParamsCut));
        Assert.Equal([true, true, false, true], r.Calls.Select(c => c.ResultCut));
        Assert.Null(r.Calls[1].Params);
        RecordStateResult state = s.Recorder.State();
        Assert.Equal((4, 2, 3), (state.Calls, state.Dropped, state.Cut));
    }

    [Fact]
    public async Task Many_callers_at_once()
    {
        RpcServer s = Server(listen: true);
        s.Recorder.Start(new());
        await Parallel.ForEachAsync(Enumerable.Range(0, 200), new ParallelOptions { MaxDegreeOfParallelism = 16 }, async (n, ct) =>
        {
            using Se2Client client = Client(s);
            Assert.Equal(n, (await client.CallPluginAsync<JsonElement>("echo", new { n }, ct)).GetProperty("n").GetInt32());
        });
        Recording r = s.Recorder.Stop();
        Assert.Equal(Enumerable.Range(1, 200), r.Calls.Select(c => c.Seq));
        Assert.Equal(Enumerable.Range(0, 200), r.Calls.Select(c => c.Params!.Value.GetProperty("n").GetInt32()).Order());
        Assert.All(r.Calls, c => Assert.Equal(c.Params!.Value.GetRawText(), c.Result!.Value.GetRawText()));
        Assert.Equal(r.Calls.Select(c => c.AtMs).Order(), r.Calls.Select(c => c.AtMs));
    }

    [Fact]
    public async Task A_call_that_ends_after_stop_still_gets_its_answer()
    {
        RpcServer s = Server();
        var gate = new TaskCompletionSource<object?>();
        s.Register("slow", (_, _) => gate.Task);
        s.Recorder.Start(new());
        Task<JsonRpcResponse> call = Send(s, "slow");
        Assert.Null(Assert.Single(s.Recorder.Stop().Calls).DurationMs);
        gate.SetResult(5);
        await call;
        RecordedCall done = Assert.Single(s.Recorder.Get().Calls);
        Assert.NotNull(done.DurationMs);
        Assert.Equal(5, done.Result!.Value.GetInt32());
    }
}

/// <summary>A made-up session, for the exporter.</summary>
internal sealed class Session
{
    private double _now;
    public Recording Recording { get; } = new() { Name = "fly the ship", StartedAt = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero) };

    /// <summary><paramref name="after"/>: ms since the last call ended.</summary>
    public Session Call(string method, object? p, object? result, double after = 10, double takes = 5, int? error = null, string message = "no")
    {
        _now += after;
        Recording.Calls.Add(new RecordedCall
        {
            Seq = Recording.Calls.Count + 1,
            Method = method,
            AtMs = _now,
            DurationMs = takes,
            Params = p == null ? null : JsonSerializer.SerializeToElement(p, Json.Options),
            Result = result == null ? null : JsonSerializer.SerializeToElement(result, Json.Options),
            Error = error is { } code ? new JsonRpcError { Code = code, Message = message } : null,
        });
        _now += takes;
        return this;
    }

    /// <summary>The next call comes in while the last one still runs.</summary>
    public Session Back(double ms)
    {
        _now -= ms;
        return this;
    }

    public ExportResult Export(string? name = null) => TestExporter.ToXunit(Recording, name);
}

/// <summary>Recordings as C# tests.</summary>
public sealed class ExportTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("se2t-record-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static readonly List<MetadataReference> Libraries = [.. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator).Where(p => p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).Select(p => MetadataReference.CreateFromFile(p))];

    /// <summary>Compiles it the way a test project does, and accepts no warnings.</summary>
    internal static Assembly Compile(string code)
    {
        var compilation = CSharpCompilation.Create("Recorded" + Guid.NewGuid().ToString("N"), [CSharpSyntaxTree.ParseText(code)], Libraries,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable,
                // The SDK turns these two off as well: they are about versions of .NET itself.
                specificDiagnosticOptions: [new("CS1701", ReportDiagnostic.Suppress), new("CS1702", ReportDiagnostic.Suppress)]));
        using var image = new MemoryStream();
        var result = compilation.Emit(image);
        var problems = result.Diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning).ToList();
        Assert.True(result.Success && problems.Count == 0, string.Join("\n", problems) + "\n" + code);
        return Assembly.Load(image.ToArray());
    }

    private static string Body(ExportResult r)
    {
        Compile(r.Code);
        return r.Code[r.Code.IndexOf("Recorded_session()", StringComparison.Ordinal)..];
    }

    private static EntityInfo Grid(string id, string name = "Miner", Vec3? velocity = null) =>
        new() { Id = id, TypeName = "CubeGridEntity", DisplayName = name, Position = new(1, 2, 3), Velocity = velocity };

    // ---- all methods ----

    /// <summary>A call of every method, with parameters and a result as the agent gives them. "1" stands for the session's ids.</summary>
    private static Session Everything(string s = "1")
    {
        string ship = $"{s}00:1", seat = $"{s}01:1", cargo = $"{s}02:1", me = $"{s}03:1", placed = $"{s}04:1", planet = $"{s}05:1", rock = $"{s}06:1", one = $"{s}08:1";
        Vec3 up = new(0, 10, 0.5);
        int[] cell = [1, 2, -3];
        var motion = new ShipMotion { Speed = 0 };
        var alive = new CharacterState { Id = me, Name = "Tester", Alive = true, Health = new(80, 100), Movement = "Walking", Position = up };
        var details = new BlockDetails { Id = seat, GridId = ship, TypeId = "Seat", TypeName = "Seat", CustomName = "Pilot \"1\"", Cell = cell, Enabled = true };
        var contents = new InventoryContents { TargetId = cargo, Inventories = [new InventoryInfo()] };
        var change = new InventoryChange { Amount = 12.5 };
        var gone = new GridAftermath { GridId = ship, GridName = "Miner", BlocksLeft = 1, SplitOff = [new GridPiece { Id = $"{s}07:1", Blocks = 2 }] };
        return new Session()
            .Call(Methods.WorldCreate, new WorldCreateParams { Scenario = "EmptyWorld" }, new WorldStateResult { State = "loaded" })
            .Call(Methods.Ping, null, new PingResult { WorldLoaded = true })
            .Call(Methods.WorldState, null, new WorldStateResult { State = "loaded" })
            .Call(Methods.WorldList, null, new WorldListResult())
            .Call(Methods.WorldMode, new WorldModeParams { Mode = WorldModes.Survival }, new WorldModeResult { Mode = WorldModes.Survival })
            .Call(Methods.ModsList, null, new ModsListResult())
            .Call(Methods.ModsCheck, new ModsCheckParams { Definitions = [new() { Id = "b1c2d3e4-0000-0000-0000-000000000001", Kind = ModDefinitionKinds.Block }, new() { Id = "b1c2d3e4-0000-0000-0000-000000000002" }], Mentions = ["My \"mod\""] },
                new ModsCheckResult { Definitions = [new() { Loaded = true }, new() { Loaded = true }] })
            .Call(Methods.PluginsList, null, new[] { new PluginInfo { Name = "My\\Plugin", Loaded = true, Path = @"C:\mods\My.dll" }, new PluginInfo { Name = "SE2.TestFramework.Agent", Loaded = true, Path = @"C:\agent.dll" } })
            .Call(Methods.PluginsPatches, new PatchesParams { ConflictsOnly = true }, new PatchesResult())
            .Call(Methods.LogMark, new LogMarkParams { Label = "start" }, new LogMark { Mark = 700 })
            .Call(Methods.EventsMark, null, new EventMark { Mark = 40 })
            .Call(Methods.BlueprintsList, null, new List<BlueprintInfo>())
            .Call(Methods.GridsSpawn, new SpawnParams { Blueprint = "miner", Position = up, Orientation = new(0, 0.5, 0, 0.5) }, new SpawnResult { Grids = [Grid(ship)] })
            .Call(Methods.GridsCreate, new GridCreateParams { Block = "Lamp", Position = up, Name = "One", Static = true }, new SpawnResult { Grids = [Grid(one, "One")] })
            .Call(Methods.EntitiesDelete, new EntitySelectorParams { Selector = one }, new DeleteResult { Deleted = 1, Ids = [one] })
            .Call(Methods.BlueprintsCreate, new BlueprintCreateParams { Selector = ship, Name = "copy" }, new BlueprintCreateResult { Key = "copy-1", Name = "copy" })
            .Call(Methods.EntitiesQuery, new EntitiesQueryParams { TypeContains = "Grid", Near = up, Radius = 50 }, new EntitiesQueryResult { Entities = [Grid(ship)], TotalMatched = 1 })
            .Call(Methods.EntitiesGet, new EntitySelectorParams { Selector = $"id:{ship}", IncludeComponents = true }, Grid(ship, velocity: Vec3.Zero))
            .Call(Methods.BlocksList, new BlocksListParams { Grid = ship }, new BlocksListResult { GridId = ship, GridName = "Miner", TotalMatched = 2, Blocks = [details, new BlockInfo { Id = cargo, TypeName = "Cargo", TypeId = "Cargo", CustomName = "Cargo", Cell = [0, 0, 0] }] })
            .Call(Methods.BlocksGet, new BlockRef { Block = seat }, details)
            .Call(Methods.BlocksSet, new BlockSetParams { Block = cargo, Enabled = false, CustomName = "Box", Settings = new() { ["a b"] = 1.5, ["list"] = new[] { "x" } } }, details with { Id = cargo, Enabled = false, CustomName = "Box" })
            .Call(Methods.BlocksTypes, new BlockTypesParams { NameContains = "seat", Limit = 5 }, new BlockTypesResult { Types = [new BlockType { Name = "Seat" }], TotalMatched = 1 })
            .Call(Methods.BlocksPlace, new BlockPlaceParams { Grid = ship, Type = "Lamp", Cell = [4, 4, 4], Forward = "up", Up = "forward" }, new BlockPlaceResult { Block = new BlockDetails { Id = placed, GridId = ship, TypeId = "Lamp", TypeName = "Lamp", Cell = [4, 4, 4] } })
            .Call(Methods.BlocksDamage, new BlockDamageParams { Block = placed, Fraction = 0.25 }, new BlockDamageResult { BlockId = placed, TypeId = "Lamp" })
            .Call(Methods.BlocksRepair, new BlockRepairParams { Block = placed, Ratio = 1 }, new BlockRepairResult { BlockId = placed, HealthAfter = 1 })
            .Call(Methods.BlocksRemove, new BlockRef { Block = placed }, new BlockRemoveResult { BlockId = placed, TypeId = "Lamp", Grid = gone })
            .Call(Methods.GridsPower, new GridPowerParams { Grid = ship, On = true }, new GridPowerResult { GridId = ship, GridName = "Miner", On = true })
            .Call(Methods.GridsStatic, new GridStaticParams { Grid = ship, Static = false }, new GridStaticResult { GridId = ship, GridName = "Miner" })
            .Call(Methods.GridsVelocity, new GridVelocityParams { Grid = ship, Linear = up }, new GridVelocityResult { GridId = ship, GridName = "Miner", Linear = up })
            .Call(Methods.ItemsTypes, new ItemsTypesParams { NameContains = "ore" }, new ItemsTypesResult { Items = [new ItemType { Name = "Ore" }] })
            .Call(Methods.InventoryGet, new InventoryTarget { Block = cargo, Index = 0 }, contents)
            .Call(Methods.InventoryAdd, new InventoryAddParams { Target = new() { Block = cargo }, Item = "Ore", Amount = 12.5 }, change)
            .Call(Methods.InventoryMove, new InventoryMoveParams { From = new() { Block = cargo }, To = new() { Entity = "player:local" }, Item = "Ore" }, change)
            .Call(Methods.InventoryRemove, new InventoryRemoveParams { Target = new() { Entity = cargo }, Item = "Ore", Amount = 12.5 }, change)
            .Call(Methods.PlayerGet, null, new PlayerInfo { Name = "Tester", Character = new EntityInfo { Id = me, TypeName = "CharacterEntity" } })
            .Call(Methods.PlayerTeleport, new TeleportParams { Position = up, Offset = new(1, 0, 0) }, new TeleportResult { Ok = true, After = new(1, 10, 0.5) })
            .Call(Methods.PlayerSit, new BlockRef { Block = seat }, new PlayerInfo { Seated = true, SeatGrid = Grid(ship) })
            .Call(Methods.ShipState, new ShipParams { Grid = ship }, new ShipStateResult { GridId = ship, GridName = "Miner", Dampeners = "on", Motion = motion })
            .Call(Methods.ShipDampeners, new ShipDampenersParams { Grid = ship, On = true }, new ShipDampenersResult { GridId = ship, Dampeners = "on" })
            .Call(Methods.ShipControl, new ShipControlParams { Grid = ship, Move = new(0, 0, 1), Rotate = new(0.1, 0, 0), Ticks = 30 }, new ShipControlResult { GridId = ship, TicksHeld = 30, Before = motion, After = motion })
            .Call(Methods.ShipStop, new ShipParams { Grid = ship }, new ShipStopResult { GridId = ship, Motion = motion })
            .Call(Methods.PlayerStand, null, new PlayerInfo())
            .Call(Methods.CharacterGet, new CharacterParams(), alive)
            .Call(Methods.CharacterSet, new CharacterSetParams { Character = me, Health = 80 }, alive)
            .Call(Methods.CharacterJetpack, new CharacterJetpackParams { On = true, Character = me }, new CharacterJetpackResult { Id = me, Jetpack = true })
            .Call(Methods.CharacterKill, new CharacterParams { Character = me }, alive with { Alive = false })
            .Call(Methods.PlayerRespawn, new PlayerRespawnParams { Position = up, Force = true }, new PlayerRespawnResult { Character = alive })
            .Call(Methods.EnvPlanets, null, new EnvPlanetsResult { Planets = [new PlanetInfo { Id = planet, Name = "Verdure" }] })
            .Call(Methods.EnvGravity, new EnvPlaceParams { Entity = planet }, new EnvGravityResult { G = 0.98 })
            .Call(Methods.EnvSurface, new EnvPlaceParams { Point = up }, new EnvSurfaceResult { PlanetId = planet, PlanetName = "Verdure" })
            .Call(Methods.EnvAir, new EnvAirParams { Entity = ship }, new EnvAirResult { EntityId = ship, Density = 0.7 })
            .Call(Methods.EnvRaycast, new EnvRaycastParams { FromPoint = up, ToEntity = ship, Ignore = [me] }, new EnvRaycastResult { Hit = true, Kind = "CubeGridEntity", EntityId = ship, Name = "Miner" })
            .Call(Methods.SimState, null, new SimState { Tick = 5 })
            .Call(Methods.SimPause, null, new SimState { Paused = true, Tick = 6 })
            .Call(Methods.SimStep, new SimStepParams { Frames = 60 }, new SimState { Paused = true, Tick = 66 })
            .Call(Methods.SimResume, null, new SimState { Tick = 67 })
            .Call(Methods.WaitUntil, new WaitParams { Condition = new() { Kind = WaitKinds.Near, Entity = ship, Point = up, Radius = 5 }, TimeoutMs = 2500 }, new WaitResult { Met = true })
            .Call(Methods.EventsRead, new EventsReadParams { Since = 40, Type = EventTypes.EntityAdded }, new EventsReadResult { TotalMatched = 1, Mark = 41, Events = [new GameEvent { Seq = 41, Type = EventTypes.EntityAdded, EntityId = rock, Kind = "Debris" }] })
            .Call(Methods.EventsWait, new EventsWaitParams { Type = EventTypes.BlockDamaged, Since = 41 }, new GameEvent { Seq = 42, Type = EventTypes.BlockDamaged, EntityId = seat, GridId = ship, GridName = "Miner", Cell = cell })
            .Call(Methods.Screenshot, new ScreenshotParams { Path = @"C:\shots\a.png", HideUi = true }, new ScreenshotResult { Path = @"C:\shots\a.png" })
            .Call(Methods.LogRead, new LogReadParams { Since = 700, Contains = "hi" }, new LogReadResult { Entries = [new LogEntry()], Mark = 710 })
            .Call(Methods.ErrorsSince, new ErrorsSinceParams { Since = 710, IncludeThrown = true }, new ErrorsSinceResult { Mark = 711 })
            .Call("my.method", new { target = ship, value = -4.5, list = new object[] { 1, "a", true } }, new { ok = true, count = 3 })
            .Call(Methods.EntitiesDelete, new EntitySelectorParams { Selector = ship }, new DeleteResult { Deleted = 1, Ids = [ship] })
            .Call(Methods.WorldUnload, new WorldUnloadParams(), new WorldStateResult());
    }

    private static readonly string[] AllMethods = [.. typeof(Methods).GetFields().Select(f => (string)f.GetRawConstantValue()!)];
    private static readonly string[] ByTheFixture = [Methods.WorldLoad, Methods.WorldCreate, Methods.WorldUnload];

    [Fact]
    public void Every_method_is_exported_and_compiles()
    {
        string[] called = [.. Everything().Recording.Calls.Select(c => c.Method)];
        Assert.Empty(AllMethods.Except(called).Except(RecordRules.Own).Except([Methods.WorldLoad]));
        Assert.Equal(AllMethods.Except(RecordRules.Own).Except(ByTheFixture).Order(), Mappings.All.Keys.Order());

        ExportResult r = Everything().Export();
        string body = Body(r);
        Assert.Equal("FlyTheShipTests", r.ClassName);
        Assert.Equal(0, r.Todos);
        Assert.Equal(2, r.Code.Split("Left out:").Length - 1); // create and unload
        // Typed calls, but for the plugin's.
        Assert.Equal(1, r.Code.Split("CallPluginAsync").Length - 1);
        Assert.Contains("""Plugins = { "C:\\mods\\My.dll" }""", r.Code);
        Assert.Contains("Scenario = \"EmptyWorld\"", r.Code);
        Assert.Contains("ship.Grids[0].Id", body);
        Assert.Contains("CreateGridAsync(new GridCreateParams { Block = \"Lamp\"", body);
        Assert.Contains("DeleteEntityAsync(ship2.Grids[0].Id)", body);
        Assert.Contains("Definitions = [new ExpectedDefinition { Id = \"b1c2d3e4-0000-0000-0000-000000000001\", Kind = ModDefinitionKinds.Block }", body);
        Assert.DoesNotMatch(@"\b10\d:1\b", r.Code);
        Assert.DoesNotContain("Delay", r.Code);
        Assert.DoesNotContain("a.png", r.Code);
    }

    [Fact]
    public void No_parameters_and_defaults_compile_too()
    {
        var s = new Session();
        foreach (string method in Mappings.All.Keys)
            s.Call(method, null, new { });
        Compile(s.Export().Code);
    }

    [Fact]
    public void Numbers_do_not_depend_on_the_culture()
    {
        string expected = Everything().Export().Code;
        CultureInfo before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("ar-SA");
            Assert.Equal(expected, Everything().Export().Code);
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            Assert.Equal(expected, Everything().Export().Code);
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    // ---- running one ----

    [Fact]
    public async Task An_exported_test_runs_and_makes_the_recorded_calls()
    {
        Assembly test = Compile(Everything("1").Export().Code);
        // Another session of the game: the same answers, but with other ids.
        List<RecordedCall> expected = [.. Everything("7").Recording.Calls.Where(c => !ByTheFixture.Contains(c.Method))];
        var answers = new ConcurrentQueue<RecordedCall>(expected);
        using var server = new RpcServer();
        foreach (string method in expected.Select(c => c.Method).Distinct())
            server.Register(method, (request, _) => answers.TryDequeue(out RecordedCall? next) && next.Method == request.Method
                ? Task.FromResult<object?>(next.Result)
                : throw new RpcException(ErrorCodes.InternalError, $"expected {next?.Method}, got {request.Method}"));
        server.Recorder.Start(new RecordStartParams { IncludeStatus = true });
        server.Start(ClientTests.FreePort(), attempts: 100);

        await Run(test, server);

        List<RecordedCall> made = server.Recorder.Stop().Calls;
        Assert.Equal(expected.Select(c => c.Method), made.Select(c => c.Method));
        string all = string.Join("\n", made.Select(c => c.Params?.GetRawText()));
        Assert.DoesNotMatch(@"\b10\d:1\b", all); // ids of the recorded session
        Assert.Contains("700:1", all);
        // Where no id was replaced by a name or a cell, the parameters are the same.
        string[] same = [Methods.GridsSpawn, Methods.GridsCreate, Methods.ModsCheck, Methods.BlueprintsCreate, Methods.BlocksPlace, Methods.BlocksDamage, Methods.GridsVelocity, Methods.ShipControl, Methods.WaitUntil,
            Methods.EventsRead, Methods.EventsWait, Methods.LogRead, Methods.ErrorsSince, Methods.EntitiesDelete, Methods.EnvGravity, "my.method"];
        foreach (var (e, m) in expected.Zip(made).Where(x => same.Contains(x.First.Method)))
            Assert.True(Plain(e) == Plain(m), $"{e.Method}: {e.Params} but was {m.Params}");
    }

    /// <summary>The client writes id:1:2 for 1:2.</summary>
    private static string Plain(RecordedCall c) => c.Params!.Value.GetRawText().Replace("\"id:", "\"");

    /// <summary>Calls the test method with a client for the server. No fixture: that would start the game.</summary>
    private static async Task Run(Assembly test, RpcServer server)
    {
        using var client = new Se2Client(new EndpointInfo { Port = server.Port, Token = server.Token, Pid = Environment.ProcessId });
        object game = Activator.CreateInstance(typeof(Se2Game), BindingFlags.NonPublic | BindingFlags.Instance, null, [client, true, null], null)!;
        object fixture = Activator.CreateInstance(test.GetTypes().Single(t => t.IsSubclassOf(typeof(Se2GameFixture))))!;
        typeof(Se2GameFixture).GetField("_game", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(fixture, game);
        Type type = test.GetTypes().Single(t => t.IsSubclassOf(typeof(Se2Test)));
        object instance = Activator.CreateInstance(type, fixture, null)!;
        await (Task)type.GetMethod("Recorded_session")!.Invoke(instance, null)!;
    }

    [Fact]
    public async Task Overlapping_calls_are_started_and_awaited_later()
    {
        var control = new ShipControlParams { Grid = "name:Miner", Move = new(0, 0, 1), Ticks = 600 };
        var s = new Session()
            .Call(Methods.ShipControl, control, new ShipControlResult { GridId = "1:1", TicksHeld = 20, Stopped = true }, takes: 1000)
            .Back(900)
            .Call(Methods.ShipStop, new ShipParams { Grid = "name:Miner" }, new ShipStopResult { GridId = "1:1" });
        ExportResult r = s.Export();
        Assert.Contains("var running = Game.ControlShipAsync(", Body(r));

        // The answer to control comes only after stop, so this hangs when control is awaited first.
        var stopped = new TaskCompletionSource();
        using var server = new RpcServer();
        server.Register(Methods.ShipControl, async (_, ct) => { await stopped.Task.WaitAsync(TimeSpan.FromSeconds(20), ct); return s.Recording.Calls[0].Result; });
        server.Register(Methods.ShipStop, (_, _) => { stopped.TrySetResult(); return Task.FromResult<object?>(s.Recording.Calls[1].Result); });
        server.Start(ClientTests.FreePort(), attempts: 100);
        await Run(Compile(r.Code), server);
    }

    [Fact]
    public void A_wait_for_an_event_that_another_call_caused_gets_a_mark()
    {
        string body = Body(new Session()
            .Call(Methods.EventsWait, new EventsWaitParams { Type = EventTypes.EntityRemoved }, new GameEvent { Seq = 9, Type = EventTypes.EntityRemoved, EntityId = "5:1" }, takes: 1000)
            .Back(500)
            .Call(Methods.EntitiesDelete, new EntitySelectorParams { Selector = "name:Rock" }, new DeleteResult { Deleted = 1 }, takes: 5)
            .Export());
        int mark = body.IndexOf("var eventMark = await Game.MarkEventsAsync();", StringComparison.Ordinal), delete = body.IndexOf("DeleteEntityAsync", StringComparison.Ordinal),
            wait = body.IndexOf("Since = eventMark.Mark", StringComparison.Ordinal);
        Assert.True(mark >= 0 && mark < delete && delete < wait, body);
    }

    // ---- ids ----

    [Fact]
    public void Ids_become_names_places_or_a_todo()
    {
        string body = Body(new Session()
            .Call(Methods.EntitiesQuery, new EntitiesQueryParams(), new EntitiesQueryResult { TotalMatched = 4, Entities = [Grid("1:1", "Base"), Grid("2:1", "Twin"), Grid("3:1", "twin"), new() { Id = "4:1", TypeName = "Planet", DisplayName = "Verdure" }] })
            .Call(Methods.EntitiesDelete, new EntitySelectorParams { Selector = "1:1" }, null)
            .Call(Methods.EntitiesDelete, new EntitySelectorParams { Selector = "2:1" }, null)
            .Call(Methods.EntitiesDelete, new EntitySelectorParams { Selector = "4:1" }, null)
            .Call(Methods.EntitiesDelete, new EntitySelectorParams { Selector = "9:1" }, null)
            .Call(Methods.BlocksList, new BlocksListParams { Grid = "1:1" }, new BlocksListResult { GridId = "1:1", GridName = "Base", Blocks = [new() { Id = "5:1", Cell = [1, 0, 2] }, new() { Id = "6:1", CustomName = "Door", TypeName = "DoorType", Cell = [2, 0, 2] }] })
            .Call(Methods.BlocksGet, new BlockRef { Block = "5:1" }, null)
            .Call(Methods.BlocksRemove, new BlockRef { Block = "6:1" }, null)
            .Export());
        Assert.Contains("DeleteEntityAsync(\"name:Base\")", body);
        foreach (string id in new[] { "2:1", "4:1", "9:1" }) // a name twice, a planet, never seen
            Assert.Matches($"""// TODO: {id} is an id.*\n\s*await Game\.DeleteEntityAsync\("{id}"\)""", body);
        Assert.Contains("""GetBlockAsync(new BlockRef { Grid = "name:Base", Cell = [1, 0, 2] })""", body);
        Assert.Contains("""RemoveBlockAsync(new BlockRef { Grid = "name:Base", Name = "Door" })""", body);
    }

    [Fact]
    public void Ids_of_another_world_are_forgotten()
    {
        ExportResult r = new Session()
            .Call(Methods.WorldCreate, new WorldCreateParams { Scenario = "A" }, null)
            .Call(Methods.EntitiesGet, new EntitySelectorParams { Selector = "name:Base" }, Grid("1:1", "Base"))
            .Call(Methods.WorldLoad, new WorldLoadParams { Save = "B" }, null)
            .Call(Methods.EntitiesDelete, new EntitySelectorParams { Selector = "1:1" }, null)
            .Export();
        Assert.Contains("Scenario = \"A\"", r.Code);
        Assert.Contains("make the rest a test of its own", Body(r));
        Assert.Contains("DeleteEntityAsync(\"1:1\")", r.Code);
        Assert.Equal(2, r.Todos);
    }

    [Fact]
    public void A_block_with_a_new_name_is_not_called_by_the_old_one()
    {
        var door = new BlockDetails { Id = "5:1", GridId = "1:1", CustomName = "Door", TypeName = "T", Cell = [1, 0, 2] };
        string body = Body(new Session()
            .Call(Methods.BlocksList, new BlocksListParams { Grid = "name:Base" }, new BlocksListResult { GridId = "1:1", GridName = "Base", Blocks = [door] })
            .Call(Methods.BlocksSet, new BlockSetParams { Block = "5:1", CustomName = "Gate" }, door with { CustomName = "Gate" })
            .Call(Methods.BlocksRemove, new BlockRef { Block = "5:1" }, null)
            .Export());
        Assert.Contains("Name = \"Door\", CustomName = \"Gate\"", body);
        Assert.Contains("""RemoveBlockAsync(new BlockRef { Grid = "name:Base", Cell = [1, 0, 2] })""", body);
    }

    [Fact]
    public void Calls_before_the_first_world_change_belong_to_another_world()
    {
        ExportResult r = new Session()
            .Call(Methods.GridsSpawn, new SpawnParams { Blueprint = "miner" }, new SpawnResult { Grids = [Grid("1:1")] })
            .Call(Methods.WorldCreate, new WorldCreateParams { Scenario = "Moon", Mode = "creative" }, new WorldStateResult())
            .Call(Methods.EntitiesQuery, new EntitiesQueryParams { TypeContains = "Grid" }, new EntitiesQueryResult())
            .Export();
        Assert.DoesNotContain("Scenario =", r.Code);
        Assert.Matches("// TODO: world.create \"Moon\" is left out.*make the rest a test of its own", Body(r));
        Assert.DoesNotContain("WorldModeAsync", r.Code);
    }

    [Fact]
    public void Calls_that_work_in_the_menu_belong_to_no_world()
    {
        ExportResult r = new Session()
            .Call(Methods.Ping, null, new PingResult())
            .Call(Methods.WorldState, null, new WorldStateResult())
            .Call(Methods.WorldList, null, new WorldListResult())
            .Call(Methods.PlayerGet, null, null, error: ErrorCodes.NoWorldLoaded)
            .Call(Methods.WorldCreate, new WorldCreateParams { Scenario = "Moon" }, new WorldStateResult())
            .Export();
        Assert.Contains("Scenario = \"Moon\"", r.Code);
        Assert.Equal(0, r.Todos);
        // The fixture's game is not in the menu.
        Assert.DoesNotContain("Assert.", Body(r));
    }

    [Theory]
    [InlineData(Methods.WorldCreate)]
    [InlineData(Methods.WorldLoad)]
    public void The_mode_and_mods_of_the_world_are_not_lost(string method)
    {
        var s = new Session().Call(method, new { scenario = "Moon", save = "Mine", mode = "Survival", mods = new[] { "Big Guns" } }, new WorldStateResult());
        string body = Body(s.Export());
        Assert.Contains("await Game.WorldModeAsync(WorldModes.Survival);", body);
        Assert.Matches("// TODO: .*mods.*Big Guns", body);
    }

    [Theory]
    [InlineData("11111111-1111-1111-1111-111111111111", @"C:\mods\Big")]
    [InlineData("LOCAL:Big Guns", @"C:\mods\Big")]
    [InlineData("big guns", null)] // the Workshop has one with that name too
    [InlineData("777", null)] // a Workshop mod has no folder
    [InlineData("local:777", null)]
    [InlineData("Broken", null)] // no full path
    [InlineData("Never listed", null)]
    public void Mods_become_folders_when_the_recording_has_them(string mod, string? folder)
    {
        ExportResult r = new Session()
            .Call(Methods.WorldCreate, new WorldCreateParams { Scenario = "Moon", Mods = [mod, "Other"] }, new WorldStateResult { Mods = [new() { Id = "2", Name = "Other", Path = "D:\\my \"mods\"\\Other" }] })
            .Call(Methods.ModsList, null, new ModsListResult { Available =
            [
                new() { Id = "11111111-1111-1111-1111-111111111111", Name = "Big Guns", Path = @"C:\mods\Big" },
                new() { Id = "22222222-1111-1111-1111-111111111111", Name = "Big Guns", Source = ContentSources.Workshop, WorkshopId = "777" },
                new() { Id = "3", Name = "Broken", Path = "Broken" },
            ] })
            .Export();
        Body(r);
        string other = "\"D:\\\\my \\\"mods\\\"\\\\Other\"";
        Assert.Contains(folder == null ? $"Mods = {{ {other} }}" : $"Mods = {{ {Code.Text(folder)}, {other} }}", r.Code);
        Assert.Equal(folder == null ? 1 : 0, r.Todos);
        if (folder == null)
            Assert.Matches($"// TODO: .*{mod}.*Mods = .*folder", r.Code);
    }

    [Fact]
    public void A_world_without_mods_is_a_todo_too() =>
        Assert.Matches("// TODO: .*without mods", Body(new Session().Call(Methods.WorldCreate, new WorldCreateParams { Scenario = "Moon", Mods = [] }, new WorldStateResult()).Export()));

    // ---- waiting ----

    [Fact]
    public void Polling_becomes_a_wait_and_gaps_never_a_sleep()
    {
        var ask = new EntitySelectorParams { Selector = "name:Miner" };
        string body = Body(new Session()
            .Call(Methods.EntitiesGet, ask, null, error: ErrorCodes.NotFound)
            .Call(Methods.EntitiesGet, ask, null, after: 500, error: ErrorCodes.NotFound)
            .Call(Methods.EntitiesGet, ask, Grid("1:1", velocity: new(0, 0, 20)), after: 8000)
            .Call(Methods.PlayerStand, null, new PlayerInfo())
            .Call(Methods.EntitiesGet, ask, Grid("1:1", velocity: new(0, 0, 0.1)), after: 3000)
            .Call(Methods.PlayerStand, null, new PlayerInfo())
            .Call(Methods.PlayerGet, null, new PlayerInfo(), after: 4000)
            .Call(Methods.SimState, null, new SimState { Tick = 100 })
            .Call(Methods.SimState, null, new SimState { Tick = 160 }, after: 1000)
            .Export());
        Assert.Contains("""new WaitCondition { Kind = WaitKinds.Exists, Entity = "name:Miner" }, timeoutMs: 18000)).Met""", body);
        Assert.Contains("""new WaitCondition { Kind = WaitKinds.Slow, Entity = "name:Miner", MaxSpeed = 0.5 })).Met""", body);
        Assert.Matches(@"// TODO: 4 s passed here.*\n\s*Assert\.False\(\(await Game\.GetPlayerAsync", body);
        Assert.Matches(@"PauseAsync\(\);\s*await Game\.StepAsync\(60\);\s*await Game\.ResumeAsync", body);
        Assert.DoesNotContain("ThrowsAsync", body);
        Assert.DoesNotContain("Delay", body);
    }

    [Fact]
    public void Reading_events_until_one_comes_is_a_wait_for_it()
    {
        var read = new EventsReadParams { Since = 3, Type = EventTypes.PlayerSeated };
        string body = Body(new Session()
            .Call(Methods.EventsMark, null, new EventMark { Mark = 3 })
            .Call(Methods.EventsRead, read, new EventsReadResult { Mark = 3 })
            .Call(Methods.EventsRead, read, new EventsReadResult { Mark = 4, TotalMatched = 1, Events = [new GameEvent()] }, after: 700)
            .Export());
        Assert.Contains("WaitForEventAsync(new EventsWaitParams { Type = EventTypes.PlayerSeated, Since = eventMark.Mark })", body);
    }

    [Fact]
    public void Failed_cut_and_unfinished_calls()
    {
        var s = new Session()
            .Call(Methods.PlayerStand, null, null, error: ErrorCodes.InvalidParams, message: "not\nseated */")
            .Call(Methods.PlayerGet, null, null, error: ErrorCodes.NoWorldLoaded)
            .Call(Methods.BlocksGet, new BlockRef(), null, error: ErrorCodes.InvalidParams)
            .Call(Methods.EntitiesGet, new { selector = 5 }, null, error: ErrorCodes.InvalidParams);
        s.Recording.Calls.Add(new RecordedCall { Seq = 5, Method = Methods.GridsSpawn, AtMs = 90, DurationMs = 1, ParamsCut = true });
        s.Recording.Calls.Add(new RecordedCall { Seq = 6, Method = Methods.WorldList, AtMs = 95, DurationMs = 1, ResultCut = true });
        s.Recording.Calls.Add(new RecordedCall { Seq = 7, Method = "my.slow", AtMs = 99 });
        string body = Body(TestExporter.ToXunit(s.Recording with { Dropped = 12 }));
        Assert.Contains("var error = await Assert.ThrowsAsync<Se2RpcException>(() => Game.StandAsync());", body);
        Assert.Contains("Assert.Equal(ErrorCodes.InvalidParams, error.Code);", body);
        Assert.Contains("// Failed with: not seated */", body);
        Assert.Contains("no world was loaded", body);
        Assert.Contains("don't fit the typed client", body);
        Assert.Contains("// TODO: grids.spawn is left out", body);
        Assert.Contains("too large to record, so there are no asserts", body);
        Assert.Contains("had not finished", body);
        Assert.Contains("12 more calls are missing", body);
    }

    [Theory]
    [InlineData("""{"selector":"name:A"}""", 0, 1, "Kind = WaitKinds.Exists, Entity = \"name:A\" }")]
    [InlineData("""{"selector":"name:A"}""", 1, 0, "Kind = WaitKinds.Gone, Entity = \"name:A\" }")]
    [InlineData("""{"selector":"name:A","near":{"x":1,"y":2,"z":3},"radius":50}""", 0, 1, "Kind = WaitKinds.Near, Entity = \"name:A\", Point = new Vec3(1, 2, 3), Radius = 50 }")]
    [InlineData("""{"selector":"name:A","near":{"x":1,"y":2,"z":3},"radius":50}""", 1, 0, null)]
    [InlineData("""{"selector":"name:A","typeContains":"Grid"}""", 0, 1, null)]
    [InlineData("""{"selector":"name:A","typeContains":"Grid"}""", 1, 0, null)]
    [InlineData("""{"selector":"name:A","typeContains":"Grid","near":{"x":1,"y":2,"z":3},"radius":50}""", 0, 1, null)]
    public void A_repeated_query_waits_only_for_what_it_asked(string query, int before, int after, string? condition)
    {
        JsonElement p = JsonDocument.Parse(query).RootElement;
        string body = Body(new Session()
            .Call(Methods.EntitiesQuery, p, new EntitiesQueryResult { TotalMatched = before })
            .Call(Methods.EntitiesQuery, p, new EntitiesQueryResult { TotalMatched = after })
            .Export());
        if (condition != null)
        {
            Assert.Contains(condition, body);
            return;
        }
        Assert.DoesNotContain("new WaitCondition", body);
        Assert.Contains("// TODO: the recording asked this 2 times", body);
    }

    // ---- hostile texts ----

    public static TheoryData<string> Hostile => new()
    {
        "\"); System.Environment.Exit(1); (\"", "a\nEvil();\n//", "a\r\n}}\u2028Evil();\u2029\u0085x", "*/ Evil(); /*", "\\", "\\\"", "\\u0022); Evil(); //", "{0} {Evil()}", "\"\"\"", "$\"{Evil()}\"",
        "\u202Eevil", "\u0001" + "0\u0002\u0003", "\0", "日本語 🚀 é", "\uD800", " ", "#if false", "id:1:2:3", "name:", "TODO: ",
    };

    [Theory]
    [MemberData(nameof(Hostile))]
    public void Hostile_names_stay_texts(string evil)
    {
        var s = new Session()
            .Call(Methods.WorldCreate, new WorldCreateParams { Scenario = evil, Mode = evil, Mods = [evil] }, new WorldStateResult())
            .Call(Methods.PluginsList, null, new[] { new PluginInfo { Name = evil, Loaded = true, Path = "C:\\" + evil } })
            .Call(Methods.EntitiesGet, new EntitySelectorParams { Selector = "name:x" + evil }, Grid("1:1", evil))
            .Call(Methods.EntitiesDelete, new EntitySelectorParams { Selector = "1:1" }, null, error: ErrorCodes.NotFound, message: evil)
            .Call(Methods.BlocksSet, new BlockSetParams { Grid = "1:1", Name = evil, CustomName = evil, Settings = new() { [evil] = evil } }, new BlockDetails { Id = "2:1", TypeId = evil, CustomName = evil })
            .Call(Methods.LogMark, new LogMarkParams { Label = evil }, new LogMark { Mark = 1 })
            .Call(Methods.WorldMode, new Dictionary<string, object> { ["mode"] = evil }, null)
            .Call("x" + evil, new Dictionary<string, object> { [evil] = evil }, new Dictionary<string, object> { [evil] = true, ["y"] = evil });
        ExportResult r = TestExporter.ToXunit(s.Recording with { Name = evil });
        Compile(r.Code);

        // The code has the same shape as with a harmless name: the text is only in literals and comments.
        SyntaxNode root = CSharpSyntaxTree.ParseText(r.Code).GetRoot();
        Assert.DoesNotContain(root.DescendantTokens(), t => t.IsKind(SyntaxKind.IdentifierToken) && t.ValueText is "Evil" or "Exit");
        Assert.Equal(3, root.DescendantNodes().OfType<ClassDeclarationSyntax>().Count());
        Assert.Contains(root.DescendantNodes().OfType<LiteralExpressionSyntax>(), l => l.Token.ValueText == "x" + evil);
        Assert.All(r.Code.Where(char.IsControl), c => Assert.Equal('\n', c));
    }

    [Theory]
    [InlineData("fly the ship", "FlyTheShipTests")]
    [InlineData("2 fast", "Recorded2FastTests")]
    [InlineData("日本", "RecordedSessionTests")]
    [InlineData("", "RecordedSessionTests")]
    [InlineData("a\"b", "ABTests")]
    public void Class_names_from_recordings(string recording, string expected)
    {
        Assert.Equal(expected, TestExporter.DefaultName(recording));
        Compile(TestExporter.ToXunit(new Recording { Name = recording }).Code);
    }

    [Theory]
    [InlineData("a b")]
    [InlineData("1a")]
    [InlineData("class")]
    [InlineData("")]
    [InlineData("Assert")]
    [InlineData("Vec3")]
    [InlineData("X;}")]
    public void Bad_class_names_are_refused(string name) => Assert.Throws<FormatException>(() => new Session().Export(name));

    // ---- files, CLI and MCP ----

    private string In(string file) => Path.Combine(_folder, file);

    [Fact]
    public void Files_survive_a_round_trip_and_are_never_overwritten()
    {
        Recording r = Everything().Recording;
        RecordingFile.Save(In("a.json"), r);
        Assert.Equal(TestExporter.ToXunit(r).Code, TestExporter.ToXunit(RecordingFile.Load(In("a.json"))).Code);
        Assert.Throws<IOException>(() => RecordingFile.WriteNew(In("a.json"), "x"));
        Assert.NotNull(RecordingFile.CheckNew(In("a.json")));
        Assert.NotNull(RecordingFile.CheckNew(_folder));
        Assert.NotNull(RecordingFile.CheckNew(Path.Combine(_folder, "no", "a.json")));
        Assert.Null(RecordingFile.CheckNew(In("b.json")));
        foreach (string bad in new[] { "", "{}", "[]", "null", "{\"calls\":null}", "nonsense" })
        {
            File.WriteAllText(In("bad.json"), bad);
            Assert.Throws<FormatException>(() => RecordingFile.Load(In("bad.json")));
        }
        Assert.Throws<FormatException>(() => TestExporter.ToXunit(r with { Format = 2 }));
    }

    [Fact]
    public async Task Cli_records_saves_and_exports()
    {
        using var server = new RpcServer();
        server.Register(Methods.RecordStart, (q, _) => Task.FromResult<object?>(server.Recorder.Start(q.Params!.Value.Deserialize<RecordStartParams>(Json.Options)!)));
        server.Register(Methods.RecordStop, (q, _) => Task.FromResult<object?>(server.Recorder.Stop(q.ParamsAs<RecordStopParams>())));
        server.Register(Methods.RecordState, (_, _) => Task.FromResult<object?>(server.Recorder.State()));
        server.Register(Methods.RecordGet, (_, _) => Task.FromResult<object?>(server.Recorder.Get()));
        server.Register(Methods.PlayerStand, (_, _) => Task.FromResult<object?>(new PlayerInfo()));
        server.Start(ClientTests.FreePort(), attempts: 100);
        string endpoint = In("agent.json");
        EndpointFile.Write(new EndpointInfo { Port = server.Port, Token = server.Token, Pid = Environment.ProcessId }, endpoint);
        Task<int> Run(params string[] argv) => Program.Main([.. argv, "--endpoint", endpoint]);

        Assert.Equal(0, await Run("record", "start", "stand", "up"));
        Assert.Equal(1, await Run("record", "start"));
        using (var client = new Se2Client(new EndpointInfo { Port = server.Port, Token = server.Token, Pid = Environment.ProcessId }))
            await client.StandAsync();
        Assert.Equal(0, await Run("record", "state"));
        Assert.Equal(0, await Run("record", "save", "--out", In("early.json")));
        // A bad target must not end the recording.
        Assert.Equal(2, await Run("record", "stop"));
        Assert.Equal(2, await Run("record", "stop", "--out", In("early.json")));
        Assert.True(server.Recorder.State().Running);
        Assert.Equal(0, await Run("record", "stop", "--out", In("r.json"), "--json"));
        Assert.Equal("stand up", RecordingFile.Load(In("r.json")).Name);
        Assert.DoesNotContain(server.Token, File.ReadAllText(In("r.json")));

        // Saved, so the next one may take its place. This one is not saved.
        Assert.Equal(0, await Run("record", "start", "lost"));
        server.Recorder.Begin("echo", null);
        server.Recorder.Stop(new RecordStopParams { NotKept = true });
        Assert.Equal(1, await Run("record", "start", "next"));
        Assert.Equal("lost", server.Recorder.State().Name);
        Assert.Equal(0, await Run("record", "start", "next", "--discard"));

        // From here on without the game.
        server.Dispose();
        Assert.Equal(0, await Program.Main(["record", "export", In("r.json"), "--format", "xunit", "--out", In("T.cs"), "--class", "Standing"]));
        string code = File.ReadAllText(In("T.cs"));
        Assert.Contains("class Standing(", code);
        Assert.Contains("StandAsync()", code);
        Compile(code);
        Assert.Equal(2, await Program.Main(["record", "export", In("r.json"), "--out", In("T.cs")]));
        Assert.Equal(2, await Program.Main(["record", "export", In("r.json"), "--out", In("U.cs"), "--format", "nunit"]));
        Assert.Equal(2, await Program.Main(["record", "export", In("r.json"), "--out", In("U.cs"), "--class", "a b"]));
        Assert.Equal(2, await Program.Main(["record", "export", In("none.json"), "--out", In("U.cs")]));
        Assert.Equal(2, await Program.Main(["record", "export", endpoint, "--out", In("U.cs")]));
        Assert.Equal(2, await Program.Main(["record"]));
        Assert.False(File.Exists(In("U.cs")));
        Assert.Equal(code, File.ReadAllText(In("T.cs")));
    }
}

/// <summary>The MCP tools, in the real server process.</summary>
public sealed class RecordMcpTests(McpFixture server) : IClassFixture<McpFixture>
{
    private async Task<(bool Failed, string Text)> Call(string tool, object args)
    {
        var r = await server.Client.CallToolAsync(tool, JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(args)));
        return (r.IsError == true, Assert.Single(r.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>()).Text);
    }

    [Fact]
    public async Task Export_returns_code_or_writes_a_new_file()
    {
        Recording recording = new Session().Call(Methods.PlayerStand, null, new PlayerInfo()).Recording;
        server.Agent.Respond = q => q.Method is Methods.RecordGet or Methods.RecordStop ? JsonRpcResponse.Ok(q.Id, recording) : null;

        var (failed, code) = await Call("record_export", new { });
        Assert.False(failed, code);
        Assert.StartsWith("// Made by se2test", code);
        ExportTests.Compile(code);

        var stop = await Call("record", new { action = "stop" });
        Assert.False(stop.Failed, stop.Text);
        Assert.Contains("\"calls\":1", stop.Text.Replace(" ", ""));
        Assert.DoesNotContain(Methods.PlayerStand, stop.Text);

        string path = Path.Combine(server.Folder, "Mine.cs");
        var written = await Call("record_export", new { path, className = "Mine" });
        Assert.False(written.Failed, written.Text);
        string text = File.ReadAllText(path);
        Assert.Contains("class Mine(", text);
        Assert.True((await Call("record_export", new { path })).Failed);
        Assert.Equal(text, File.ReadAllText(path));
        Assert.True((await Call("record_export", new { path = "Relative.cs" })).Failed);
        Assert.True((await Call("record_export", new { path = Path.Combine(server.Folder, "x.txt") })).Failed);
        Assert.True((await Call("record_export", new { className = "a b" })).Failed);
        Assert.True((await Call("record", new { action = "stop", name = "x" })).Failed);
    }

    [Fact]
    public async Task Start_does_not_drop_a_recording_whose_calls_nobody_got()
    {
        var recorder = new Recorder();
        server.Agent.Respond = q =>
        {
            try
            {
                return JsonRpcResponse.Ok(q.Id, q.Method switch
                {
                    Methods.RecordStart => recorder.Start(q.ParamsAs<RecordStartParams>()),
                    Methods.RecordStop => recorder.Stop(q.ParamsAs<RecordStopParams>()),
                    Methods.RecordGet => recorder.Get(),
                    _ => (object)recorder.State(),
                });
            }
            catch (RpcException ex) { return JsonRpcResponse.Fail(q.Id, ex.Code, ex.Message); }
        };
        async Task Record(string name)
        {
            recorder.Begin("echo", null);
            Assert.False((await Call("record", new { action = "stop" })).Failed);
            var refused = await Call("record", new { action = "start", name = "next" });
            Assert.True(refused.Failed, refused.Text);
            Assert.Contains($"'{name}'", refused.Text);
        }
        Assert.False((await Call("record", new { action = "start", name = "one" })).Failed);
        await Record("one");
        Assert.False((await Call("record_export", new { })).Failed);
        Assert.False((await Call("record", new { action = "start", name = "two" })).Failed);
        await Record("two");
        Assert.False((await Call("record", new { action = "start", name = "three", discard = true })).Failed);
        Assert.Equal("three", recorder.State().Name);
    }
}
