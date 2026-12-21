using System.Text.Json;
using SE2.TestFramework.Agent;
using SE2.TestFramework.Client;
using SE2.TestFramework.Extensibility;
using SE2.TestFramework.Protocol;
using SE2.TestFramework.Cli;
using SE2.TestFramework.Sdk;
using Xunit;
using Xunit.Sdk;
using RunOn = SE2.TestFramework.Agent.ExtensionMethods.RunOn;

namespace SE2.TestFramework.Protocol.Tests;

// ---------------------------------------------------------------- LogBuffer

public class LogBufferTests
{
    private static readonly LogReadParams All = new() { Limit = 1000 };

    [Fact]
    public void Mark_and_since_return_only_later_entries()
    {
        var b = new LogBuffer();
        b.Add("game", "Info", "one");
        b.Add("game", "Info", "two");
        long mark = b.Mark;
        Assert.Equal(2, mark);
        b.Add("game", "Info", "three");

        var r = b.Read(new LogReadParams { Since = mark, Limit = 100 });
        Assert.Equal(["three"], r.Entries.Select(e => e.Message));
        Assert.Equal(3, r.Mark);
        Assert.Equal(0, r.Dropped);
    }

    [Fact]
    public void Limit_keeps_the_newest()
    {
        var b = new LogBuffer();
        for (int i = 1; i <= 5; i++)
            b.Add("game", "Info", $"m{i}");
        var r = b.Read(new LogReadParams { Limit = 2 });
        Assert.Equal(["m4", "m5"], r.Entries.Select(e => e.Message));
    }

    [Fact]
    public void Contains_is_case_insensitive()
    {
        var b = new LogBuffer();
        b.Add("game", "Info", "Hello World");
        b.Add("game", "Info", "other");
        Assert.Equal(["Hello World"], b.Read(new LogReadParams { Contains = "hello w" }).Entries.Select(e => e.Message));
    }

    [Fact]
    public void Source_plugin_matches_every_plugin_source()
    {
        var b = new LogBuffer();
        b.Add("game", "Info", "g");
        b.Add("plugin:A", "Info", "a");
        b.Add("plugin:B", "Info", "b");
        b.Add("agent", "Info", "x");

        Assert.Equal(["a", "b"], b.Read(new LogReadParams { Source = "plugin", Limit = 100 }).Entries.Select(e => e.Message));
        Assert.Equal(["a"], b.Read(new LogReadParams { Source = "plugin:A", Limit = 100 }).Entries.Select(e => e.Message));
        Assert.Equal(["g"], b.Read(new LogReadParams { Source = "GAME", Limit = 100 }).Entries.Select(e => e.Message));
        Assert.Equal(4, b.Read(All).Entries.Count);
    }

    [Fact]
    public void Log_eviction_reports_dropped_only_when_since_is_given()
    {
        var b = new LogBuffer(logCapacity: 3);
        for (int i = 1; i <= 5; i++)
            b.Add("game", "Info", $"m{i}");

        var r = b.Read(new LogReadParams { Since = 0, Limit = 100 });
        Assert.Equal(["m3", "m4", "m5"], r.Entries.Select(e => e.Message));
        Assert.Equal(2, r.Dropped);
        Assert.Equal(0, b.Read(new LogReadParams { Since = 2, Limit = 100 }).Dropped);
        Assert.Equal(0, b.Read(All).Dropped);
    }

    [Fact]
    public void Errors_survive_a_chatty_log()
    {
        var b = new LogBuffer(logCapacity: 3);
        b.Add("game", "Error", "bad", ErrorKinds.LogError);
        for (int i = 0; i < 20; i++)
            b.Add("game", "Info", $"noise{i}");

        Assert.DoesNotContain(b.Read(All).Entries, e => e.Message == "bad");
        var errors = b.Errors(new ErrorsSinceParams { Since = 0 });
        Assert.Equal("bad", Assert.Single(errors.Errors).Message);
        Assert.False(errors.Dropped);
    }

    [Fact]
    public void Error_ring_reports_dropped()
    {
        var b = new LogBuffer(errorCapacity: 2);
        for (int i = 1; i <= 3; i++)
            b.Add("game", "Error", $"e{i}", ErrorKinds.LogError);
        var r = b.Errors(new ErrorsSinceParams { Since = 0 });
        Assert.True(r.Dropped);
        Assert.Equal(["e2", "e3"], r.Errors.Select(e => e.Message));
        Assert.False(b.Errors(new ErrorsSinceParams { Since = 1 }).Dropped);
    }

    [Fact]
    public void Thrown_errors_are_hidden_unless_requested()
    {
        var b = new LogBuffer();
        b.Add("plugin:A", "Error", "caught", ErrorKinds.Thrown);
        b.Add("game", "Error", "real", ErrorKinds.Exception);

        Assert.Equal(["real"], b.Errors(new ErrorsSinceParams { Since = 0 }).Errors.Select(e => e.Message));
        Assert.Equal(["caught", "real"], b.Errors(new ErrorsSinceParams { Since = 0, IncludeThrown = true }).Errors.Select(e => e.Message));
    }

    [Fact]
    public void Errors_since_and_warning()
    {
        var b = new LogBuffer();
        b.Add("game", "Error", "old", ErrorKinds.LogError);
        long mark = b.Mark;
        b.Add("game", "Error", "new", ErrorKinds.LogError);
        var r = b.Errors(new ErrorsSinceParams { Since = mark }, warning: "careful");
        Assert.Equal(["new"], r.Errors.Select(e => e.Message));
        Assert.Equal("careful", r.Warning);
        Assert.Equal(2, r.Mark);
    }

    [Fact]
    public void Very_long_messages_are_cut()
    {
        var b = new LogBuffer();
        b.Add("game", "Info", new string('x', 20000));
        var m = Assert.Single(b.Read(All).Entries).Message;
        Assert.True(m.Length < 8100);
        Assert.EndsWith("(cut)", m);
    }

    [Theory]
    [InlineData("Exception occurred: System.Foo", ErrorKinds.Exception)]
    [InlineData("   Exception occurred: System.Foo", ErrorKinds.Exception)]
    [InlineData("Exception occurred: null", null)]
    [InlineData("Assertion Failure: x > 0", ErrorKinds.Assertion)]
    [InlineData("Player joined", null)]
    [InlineData("", null)]
    [InlineData("The Exception occurred: later", null)]
    public void ClassifyPlainLine_works(string line, string? kind) =>
        Assert.Equal(kind, LogBuffer.ClassifyPlainLine(line));
}

// ---------------------------------------------------------------- ExtensionMethods

public sealed class PointData
{
    public int X;
    public int Y { get; set; }
}

public sealed record Named(string Name, int Count);

public static class RpcSamples
{
    public static string? LastSet;

    [TestRpc("m2.add")] public static int Add(int a, int b = 10) => a + b;
    [TestRpc("m2.set")] public static void Set(string value) => LastSet = value;
    [TestRpc("m2.null")] public static object? Null() => null;
    [TestRpc("m2.fields")] public static PointData Fields() => new() { X = 3, Y = 4 };
    [TestRpc("m2.record")] public static Named Record() => new("n", 2);
    [TestRpc("m2.private")] private static string Hidden() => "hidden";
    [TestRpc("m2.throws")] public static int Throws() => throw new InvalidOperationException("boom-message");
    [TestRpc("m2.asyncT")] public static async Task<int> AsyncT(int x) { await Task.Delay(10); return x * 2; }
    [TestRpc("m2.asyncVoid")] public static async Task AsyncVoid(string value) { await Task.Delay(10); LastSet = "async:" + value; }
    [TestRpc("m2.asyncThrows")] public static async Task AsyncThrows() { await Task.Delay(10); throw new InvalidOperationException("async-boom"); }
    [TestRpc("m2.engine", Thread = TestThread.Engine)] public static int OnEngine() => 1;
    [TestRpc("m2.client", Thread = TestThread.ClientTick)] public static int OnClient() => 1;
    [TestRpc("m2.any", Thread = TestThread.Any)] public static int OnAny() => 1;
    [TestRpc("m2.default")] public static int OnDefault() => 1;
}

public class BadRpcSamples
{
    [TestRpc("nodot")] public static int NoDot() => 1;
    [TestRpc("bad.instance")] public int Instance() => 1;
    [TestRpc("bad.dup")] public static int Dup1() => 1;
    [TestRpc("bad.dup")] public static int Dup2() => 1;
    [TestRpc("bad.taken")] public static int Taken() => 1;
    [TestRpc("bad.generic")] public static int Generic<T>() => 1;
    [TestRpc("bad.byref")] public static void ByRef(ref int x) { }
    [TestRpc("bad.thread", Thread = (TestThread)42)] public static int BadThread() => 1;
}

public sealed class ExtensionMethodsTests : IDisposable
{
    private static readonly List<string> Problems = new();
    private static readonly List<ExtensionMethods.Found> Found;

    static ExtensionMethodsTests()
    {
        Found = ExtensionMethods.Discover(typeof(RpcSamples).Assembly, n => n == "bad.taken", Problems);
    }

    private readonly RpcServer _server = new();
    private readonly object _lock = new();
    private RunOn? _lastThread;

    public ExtensionMethodsTests()
    {
        foreach (var f in Found.Where(f => f.Name.StartsWith("m2.")))
            _server.Register(f.Name, ExtensionMethods.CreateHandler(f, (thread, call) =>
            {
                lock (_lock) _lastThread = thread;
                return Task.FromResult(call());
            }));
        _server.Start(ClientTests.FreePort(), attempts: 100);
    }

    public void Dispose() => _server.Dispose();

    private Se2Client NewClient() =>
        new(new EndpointInfo { Port = _server.Port, Token = _server.Token, Pid = Environment.ProcessId }, timeout: TimeSpan.FromSeconds(5));

    [Fact]
    public void Finds_good_methods_including_private_ones()
    {
        var names = Found.Select(f => f.Name).ToHashSet();
        foreach (var n in new[] { "m2.add", "m2.set", "m2.private", "m2.asyncT", "m2.engine" })
            Assert.Contains(n, names);
    }

    [Fact]
    public void Reports_bad_methods_with_a_reason()
    {
        string P(string needle) => Assert.Single(Problems, p => p.Contains(needle));
        Assert.Contains("dot", P("\"nodot\""));
        Assert.Contains("static", P("Instance"));
        Assert.Contains("generic", P("Generic"));
        Assert.Contains("ref/out", P("ByRef"));
        Assert.Contains("unknown thread 42", P("BadThread"));
        Assert.Contains("already has that name", P("bad.taken"));
        Assert.Contains(nameof(BadRpcSamples), P("\"nodot\""));

        // Duplicate: exactly one of the two wins, the other is a problem.
        Assert.Single(Found, f => f.Name == "bad.dup");
        Assert.Single(Problems, p => p.Contains("bad.dup") && p.Contains("already has that name"));
        Assert.DoesNotContain(Found, f => f.Name is "nodot" or "bad.instance" or "bad.taken" or "bad.generic" or "bad.byref" or "bad.thread");
    }

    [Theory]
    [InlineData("m2.default", RunOn.ServerTick)]
    [InlineData("m2.client", RunOn.ClientTick)]
    [InlineData("m2.engine", RunOn.Engine)]
    [InlineData("m2.any", RunOn.Any)]
    public async Task Thread_is_passed_to_the_runner(string method, RunOn expected)
    {
        using var client = NewClient();
        Assert.Equal(1, await client.CallPluginAsync<int>(method));
        lock (_lock) Assert.Equal(expected, _lastThread);
    }

    [Fact]
    public async Task Named_args_and_defaults()
    {
        using var client = NewClient();
        Assert.Equal(5, await client.CallPluginAsync<int>("m2.add", new { a = 2, b = 3 }));
        Assert.Equal(12, await client.CallPluginAsync<int>("m2.add", new { a = 2 }));
        Assert.Equal(5, await client.CallPluginAsync<int>("m2.add", new { A = 2, B = 3 })); // names ignore case
    }

    [Fact]
    public async Task Private_method_is_callable()
    {
        using var client = NewClient();
        Assert.Equal("hidden", await client.CallPluginAsync<string>("m2.private"));
    }

    [Fact]
    public async Task Missing_unknown_and_wrong_type_arguments_are_invalid_params()
    {
        using var client = NewClient();

        var missing = await Assert.ThrowsAsync<Se2RpcException>(() => client.CallPluginAsync<int>("m2.add", new { b = 1 }));
        Assert.Equal(ErrorCodes.InvalidParams, missing.Code);
        Assert.Contains("'a'", missing.Message);

        var unknown = await Assert.ThrowsAsync<Se2RpcException>(() => client.CallPluginAsync<int>("m2.add", new { a = 1, zzz = 2 }));
        Assert.Equal(ErrorCodes.InvalidParams, unknown.Code);
        Assert.Contains("zzz", unknown.Message);
        Assert.Contains("a, b", unknown.Message);

        var wrong = await Assert.ThrowsAsync<Se2RpcException>(() => client.CallPluginAsync<int>("m2.add", new { a = "text" }));
        Assert.Equal(ErrorCodes.InvalidParams, wrong.Code);
        Assert.Contains("'a'", wrong.Message);

        var extra = await Assert.ThrowsAsync<Se2RpcException>(() => client.CallPluginAsync<int>("m2.default", new { q = 1 }));
        Assert.Equal(ErrorCodes.InvalidParams, extra.Code);
        Assert.Contains("nothing", extra.Message);
    }

    [Fact]
    public async Task Void_result()
    {
        using var client = NewClient();
        await client.CallPluginAsync("m2.set", new { value = "hello" });
        Assert.Equal("hello", RpcSamples.LastSet);
    }

    [Fact]
    public async Task Null_result()
    {
        using var client = NewClient();
        Assert.Null(await client.CallPluginAsync<string>("m2.null"));
    }

    [Fact]
    public async Task Fields_and_records_are_serialized()
    {
        using var client = NewClient();
        var f = await client.CallPluginAsync<JsonElement>("m2.fields");
        Assert.Equal(3, f.GetProperty("x").GetInt32());
        Assert.Equal(4, f.GetProperty("y").GetInt32());
        var r = await client.CallPluginAsync<Named>("m2.record");
        Assert.Equal(new Named("n", 2), r);
    }

    [Fact]
    public async Task Throwing_method_maps_to_PluginMethodFailed_with_message()
    {
        using var client = NewClient();
        var ex = await Assert.ThrowsAsync<Se2RpcException>(() => client.CallPluginAsync<int>("m2.throws"));
        Assert.Equal(ErrorCodes.PluginMethodFailed, ex.Code);
        Assert.Contains("boom-message", ex.Message);
        Assert.Contains("m2.throws", ex.Message);
    }

    [Fact]
    public async Task Async_methods()
    {
        using var client = NewClient();
        Assert.Equal(42, await client.CallPluginAsync<int>("m2.asyncT", new { x = 21 }));

        await client.CallPluginAsync("m2.asyncVoid", new { value = "v" });
        Assert.Equal("async:v", RpcSamples.LastSet);

        var ex = await Assert.ThrowsAsync<Se2RpcException>(() => client.CallPluginAsync("m2.asyncThrows"));
        Assert.Equal(ErrorCodes.PluginMethodFailed, ex.Code);
        Assert.Contains("async-boom", ex.Message);
    }
}

// ---------------------------------------------------------------- GameLauncher.BuildArguments

public sealed class BuildArgumentsTests : IDisposable
{
    private readonly string _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "se2t-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Dll(string name)
    {
        string p = Path.Combine(_dir, name);
        File.WriteAllText(p, "");
        return p;
    }

    private static string After(List<string> args, string flag) => args[args.IndexOf(flag) + 1];

    [Fact]
    public void Base_arguments_only()
    {
        var a = GameLauncher.BuildArguments("run.ps1", new LaunchOptions());
        Assert.Equal(["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "run.ps1"], a);
    }

    [Fact]
    public void Plugins_are_joined_with_semicolons_as_full_paths()
    {
        string a = Dll("a.dll"), b = Dll("b.dll");
        var prev = Environment.CurrentDirectory;
        var args = GameLauncher.BuildArguments("run.ps1", new LaunchOptions { Plugins = { a, b } });
        Assert.Equal($"{a};{b}", After(args, "-Plugins"));
    }

    [Fact]
    public void Relative_plugin_path_becomes_full()
    {
        string a = Dll("rel.dll");
        string rel = Path.GetRelativePath(Environment.CurrentDirectory, a);
        var args = GameLauncher.BuildArguments("run.ps1", new LaunchOptions { Plugins = { rel } });
        Assert.Equal(Path.GetFullPath(a), After(args, "-Plugins"));
    }

    [Fact]
    public void Missing_plugin_throws_FileNotFound()
    {
        string missing = Path.Combine(_dir, "nope.dll");
        var ex = Assert.Throws<FileNotFoundException>(() => GameLauncher.BuildArguments("run.ps1", new LaunchOptions { Plugins = { missing } }));
        Assert.Contains("nope.dll", ex.Message);
    }

    [Fact]
    public void Semicolon_in_path_is_rejected()
    {
        string dir = Directory.CreateDirectory(Path.Combine(_dir, "a;b")).FullName;
        string p = Path.Combine(dir, "x.dll");
        File.WriteAllText(p, "");
        var ex = Assert.Throws<ArgumentException>(() => GameLauncher.BuildArguments("run.ps1", new LaunchOptions { Plugins = { p } }));
        Assert.Contains("';'", ex.Message);
    }

    [Fact]
    public void World_and_scenario_together_are_rejected() =>
        Assert.Throws<ArgumentException>(() => GameLauncher.BuildArguments("run.ps1", new LaunchOptions { World = "W", Scenario = "S" }));

    [Fact]
    public void World_scenario_and_switches()
    {
        var w = GameLauncher.BuildArguments("run.ps1", new LaunchOptions { World = "My World", NoBuild = true, CrashReports = true });
        Assert.Equal("My World", After(w, "-World"));
        Assert.Contains("-NoBuild", w);
        Assert.Contains("-CrashReports", w);
        Assert.DoesNotContain("-Scenario", w);
        Assert.DoesNotContain("-Plugins", w);

        var s = GameLauncher.BuildArguments("run.ps1", new LaunchOptions { Scenario = "EmptyWorld" });
        Assert.Equal("EmptyWorld", After(s, "-Scenario"));
        Assert.DoesNotContain("-World", s);
        Assert.DoesNotContain("-NoBuild", s);
        Assert.DoesNotContain("-CrashReports", s);
    }
}

// ---------------------------------------------------------------- GameLauncher.WaitForAgentAsync

public sealed class WaitForAgentTests : IDisposable
{
    private readonly string _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "se2t-" + Guid.NewGuid().ToString("N"))).FullName;
    private readonly RpcServer _server = new();
    private readonly string _file;
    private List<PluginInfo> _plugins = new();

    public WaitForAgentTests()
    {
        _file = Path.Combine(_dir, "agent.json");
        _server.Register(Methods.Ping, (_, _) => Task.FromResult<object?>(new PingResult { AgentVersion = "t", GameVersion = "g" }));
        _server.Register(Methods.PluginsList, (_, _) => Task.FromResult<object?>(_plugins));
        _server.Start(ClientTests.FreePort(), attempts: 100);
    }

    public void Dispose()
    {
        _server.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private EndpointInfo Endpoint(int pid, DateTimeOffset started) =>
        new() { Port = _server.Port, Token = _server.Token, Pid = pid, StartedAt = started };

    [Fact]
    public async Task Returns_client_when_agent_is_up_and_plugins_loaded()
    {
        _plugins = [new PluginInfo { Path = "p.dll", Name = "P", Loaded = true }];
        EndpointFile.Write(Endpoint(1, DateTimeOffset.UtcNow), _file);

        using var client = await GameLauncher.WaitForAgentAsync(null, _file, TimeSpan.FromSeconds(10));
        Assert.Equal("t", (await client.PingAsync()).AgentVersion);
    }

    [Fact]
    public async Task Ignores_the_stale_endpoint_until_a_new_one_appears()
    {
        var started = DateTimeOffset.UtcNow.AddMinutes(-5);
        var stale = Endpoint(99, started);
        EndpointFile.Write(stale, _file);
        var rewrite = Task.Run(async () =>
        {
            await Task.Delay(1500);
            EndpointFile.Write(Endpoint(100, DateTimeOffset.UtcNow), _file);
        });

        var sw = System.Diagnostics.Stopwatch.StartNew();
        using var client = await GameLauncher.WaitForAgentAsync(stale, _file, TimeSpan.FromSeconds(15));
        await rewrite;
        Assert.Equal(100, client.Endpoint.Pid);
        Assert.True(sw.Elapsed >= TimeSpan.FromMilliseconds(1400), "returned before the new endpoint was written");
    }

    [Fact]
    public async Task Only_a_stale_endpoint_times_out()
    {
        var stale = Endpoint(99, DateTimeOffset.UtcNow);
        EndpointFile.Write(stale, _file);
        await Assert.ThrowsAsync<TimeoutException>(() => GameLauncher.WaitForAgentAsync(stale, _file, TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task No_endpoint_file_times_out()
    {
        var ex = await Assert.ThrowsAsync<TimeoutException>(() => GameLauncher.WaitForAgentAsync(null, _file, TimeSpan.FromSeconds(1.5)));
        Assert.Contains("did not answer", ex.Message);
    }

    [Fact]
    public async Task Unloaded_plugin_throws_PluginLoadException()
    {
        _plugins =
        [
            new PluginInfo { Path = "ok.dll", Loaded = true },
            new PluginInfo { Path = "bad.dll", Loaded = false, Error = "ctor threw" },
        ];
        EndpointFile.Write(Endpoint(1, DateTimeOffset.UtcNow), _file);

        var ex = await Assert.ThrowsAsync<PluginLoadException>(() => GameLauncher.WaitForAgentAsync(null, _file, TimeSpan.FromSeconds(10)));
        Assert.Equal("bad.dll", Assert.Single(ex.Plugins).Path);
        Assert.Contains("ctor threw", ex.Message);
    }
}

// ---------------------------------------------------------------- ErrorCheck

public class ErrorCheckTests
{
    private static ErrorEntry Err(string kind, string msg = "m") => new() { Kind = kind, Source = "game", Message = msg };
    private static readonly IReadOnlyList<LogEntry> Log = [new LogEntry { Source = "game", Message = "line" }];

    private static ErrorsSinceResult R(params ErrorEntry[] errors) => new() { Errors = errors.ToList() };

    [Fact]
    public void Passes_when_empty() => ErrorCheck.Verify(R(), false, _ => false, Log);

    [Fact]
    public void Fails_on_an_exception_and_shows_log()
    {
        var ex = Assert.ThrowsAny<XunitException>(() => ErrorCheck.Verify(R(Err(ErrorKinds.Exception, "kaboom")), false, _ => false, Log));
        Assert.Contains("kaboom", ex.Message);
        Assert.Contains("line", ex.Message);
    }

    [Fact]
    public void Thrown_is_ignored_unless_asked()
    {
        ErrorCheck.Verify(R(Err(ErrorKinds.Thrown)), false, _ => false, Log);
        Assert.ThrowsAny<XunitException>(() => ErrorCheck.Verify(R(Err(ErrorKinds.Thrown)), true, _ => false, Log));
    }

    [Fact]
    public void IsExpected_excludes_errors()
    {
        ErrorCheck.Verify(R(Err(ErrorKinds.LogError, "expected one")), false, e => e.Message == "expected one", Log);
        Assert.ThrowsAny<XunitException>(() =>
            ErrorCheck.Verify(R(Err(ErrorKinds.LogError, "a"), Err(ErrorKinds.LogError, "b")), false, e => e.Message == "a", Log));
    }

    [Fact]
    public void Fails_when_warning_is_set()
    {
        var r = new ErrorsSinceResult { Warning = "log hook missing" };
        var ex = Assert.ThrowsAny<XunitException>(() => ErrorCheck.Verify(r, false, _ => false, Log));
        Assert.Contains("log hook missing", ex.Message);
    }

    [Fact]
    public void Fails_when_errors_were_dropped()
    {
        var r = new ErrorsSinceResult { Dropped = true };
        Assert.ThrowsAny<XunitException>(() => ErrorCheck.Verify(r, false, _ => false, Log));
    }
}

// ---------------------------------------------------------------- CLI arguments

public class SessionArgsTests
{
    [Fact]
    public void Launch_collects_every_plugin()
    {
        var args = CommandLine.Parse("launch", "--plugin", "a.dll", "--plugin", "b.dll", "--PLUGIN", @"C:\My Plugins\c.dll", "--world", "W", "--wait", "90",
            "--no-build", "--crash-reports", "--agent-dir", "dir", "--endpoint", "e.json");
        var o = SessionArgs.Launch(args);
        Assert.Equal(["a.dll", "b.dll", @"C:\My Plugins\c.dll"], o.Plugins);
        Assert.Equal(("W", null, "dir", "e.json"), (o.World, o.Scenario, o.AgentDir, o.EndpointFile));
        Assert.True(o.NoBuild && o.CrashReports);
        Assert.Equal(90, args.GetValue(SessionArgs.WaitFor));
    }

    [Fact]
    public void Launch_defaults()
    {
        var args = CommandLine.Parse("launch", "--scenario", "Empty World");
        var o = SessionArgs.Launch(args);
        Assert.Empty(o.Plugins);
        Assert.Equal((null, "Empty World", null, null), (o.World, o.Scenario, o.AgentDir, o.EndpointFile));
        Assert.False(o.NoBuild || o.CrashReports || o.Direct);
        Assert.Null(args.GetValue(SessionArgs.WaitFor));
        Assert.True(SessionArgs.Launch(CommandLine.Parse("launch", "--direct")).Direct);
    }

    [Fact]
    public void Call_takes_name_value_pairs()
    {
        var (method, p) = SessionArgs.Call(CommandLine.Parse("call", "my.setSpeed", "speed=-5", "name=Blue Ship", "--json", "on=true", "list=[1,2]", "text=a=b", "empty="));
        Assert.Equal("my.setSpeed", method);
        Assert.Equal("""{"speed":-5,"name":"Blue Ship","on":true,"list":[1,2],"text":"a=b","empty":""}""", p!.ToJsonString());

        Assert.Null(SessionArgs.Call(CommandLine.Parse("call", "my.method")).Parameters);
        Assert.Contains("call needs a method", Assert.Throws<FormatException>(() => SessionArgs.Call(CommandLine.Parse("call"))).Message);
        Assert.Throws<FormatException>(() => SessionArgs.Call(CommandLine.Parse("call", "my.method", "speed")));
        Assert.Throws<FormatException>(() => SessionArgs.Call(CommandLine.Parse("call", "my.method", "=5")));
    }

    [Fact]
    public void Mark_joins_its_label()
    {
        Assert.Equal("before the jump", SessionArgs.Label(CommandLine.Parse("mark", "before", "the jump")));
        Assert.Null(SessionArgs.Label(CommandLine.Parse("mark")));
    }

    [Fact]
    public void Log_takes_filters()
    {
        Assert.Equal(new LogReadParams { Limit = 50 }, SessionArgs.Log(CommandLine.Parse("log")));
        Assert.Equal(new LogReadParams { Since = 12, Limit = 5, Contains = "--json", Source = "plugin" },
            SessionArgs.Log(CommandLine.Parse("log", "--since", "12", "--lines", "5", "--contains", "--json", "--source", "plugin")));
    }

    [Fact]
    public void Errors_takes_a_mark()
    {
        var args = CommandLine.Parse("errors", "--thrown", "--since", "7");
        Assert.Equal(7, args.GetValue(SessionArgs.Since));
        Assert.True(args.GetValue(SessionArgs.Thrown));
        args = CommandLine.Parse("errors");
        Assert.Null(args.GetValue(SessionArgs.Since));
        Assert.False(args.GetValue(SessionArgs.Thrown));
    }

    [Theory]
    [InlineData("sim", "sim")]
    [InlineData("sim state", "state")]
    [InlineData("SIM Pause", "pause")]
    [InlineData("sim resume --json", "resume")]
    [InlineData("world", "world")]
    [InlineData("world state", "state")]
    [InlineData("--json world LIST", "list")]
    public void Subcommands_have_a_default(string line, string command) =>
        Assert.Equal(command, CommandLine.Parse(line.Split(' ')).CommandResult.Command.Name);

    [Fact]
    public void Sim_step_takes_frames()
    {
        Assert.Equal(1, SessionArgs.Frames(CommandLine.Parse("sim", "step")));
        Assert.Equal(60, SessionArgs.Frames(CommandLine.Parse("sim", "step", "60")));
        Assert.Throws<FormatException>(() => SessionArgs.Frames(CommandLine.Parse("sim", "step", "x")));
        Assert.Contains("state, pause, resume, step", Assert.Throws<FormatException>(() => CommandLine.Parse("sim", "stop")).Message);
    }

    [Fact]
    public void World_takes_keys_with_spaces()
    {
        Assert.Equal("My Save 2", SessionArgs.WorldKey(CommandLine.Parse("world", "load", "My", "Save", "2"), "load", "save"));
        var create = CommandLine.Parse("world", "create", "Empty World", "--name", "Test");
        Assert.Equal("Empty World", SessionArgs.WorldKey(create, "create", "scenario"));
        Assert.Equal("Test", create.GetValue(SessionArgs.WorldName));
        Assert.True(CommandLine.Parse("world", "unload", "--force").GetValue(SessionArgs.Force));
        Assert.False(CommandLine.Parse("world", "unload").GetValue(SessionArgs.Force));

        Assert.Contains("needs a save", Assert.Throws<FormatException>(() => SessionArgs.WorldKey(CommandLine.Parse("world", "load"), "load", "save")).Message);
        Assert.Throws<FormatException>(() => CommandLine.Parse("world", "delete", "x"));
    }
}
