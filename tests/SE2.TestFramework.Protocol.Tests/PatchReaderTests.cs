using System.Reflection;
using System.Runtime.Loader;
using SE2.TestFramework.Agent;
using SE2.TestFramework.Cli;
using SE2.TestFramework.Client;
using Xunit;

namespace SE2.TestFramework.Protocol.Tests;

/// <summary>The agent's list of patches, with real Harmony patches on this process's own methods, and with stand-ins for Harmony.</summary>
public sealed class PatchReaderTests
{
    private static class Targets
    {
        public static void Both(ref int a, List<string> b) { }
        public static void One() { }
        public static void One(int a) { }
        public static void Twice() { }
    }

    private static Assembly Load(string name, string source) => new AssemblyLoadContext(name).LoadFromStream(new MemoryStream(TestPlugins.Compile(name, source)));

    /// <summary>
    /// A plugin with its own copy of Harmony. The copy gets a name of its own, as if merged into the plugin: Harmony
    /// generates code that finds it by name, and with the same name the test runner hands out the tests' copy.
    /// </summary>
    private static Assembly LoadWithHarmony(string name)
    {
        using var module = Mono.Cecil.ModuleDefinition.ReadModule(typeof(HarmonyLib.Harmony).Assembly.Location);
        module.Assembly.Name.Name = module.Name = name + "Harmony";
        using var changed = new MemoryStream();
        module.Write(changed);

        var context = new AssemblyLoadContext(name);
        Assembly harmony = context.LoadFromStream(new MemoryStream(changed.ToArray()));
        AppDomain.CurrentDomain.AssemblyResolve += (_, e) => new AssemblyName(e.Name).Name == harmony.GetName().Name ? harmony : null;
        return context.LoadFromStream(new MemoryStream(TestPlugins.Compile(name, Patcher, changed.ToArray())));
    }

    private const string Patcher = """
        public static class P
        {
            static readonly Harmony H = new Harmony(typeof(P).Assembly.GetName().Name + ".id");
            public static bool Skip() => true;
            public static void After() { }
            public static void Prefix(MethodBase m, int priority) => H.Patch(m, new HarmonyMethod(typeof(P), "Skip") { priority = priority });
            public static void Postfix(MethodBase m) => H.Patch(m, postfix: new HarmonyMethod(typeof(P), "After"));
            public static void Undo() => H.UnpatchAll(H.Id);
        }
        """;

    private static void Run(Assembly plugin, string method, params object[] args) => plugin.GetType("P")!.GetMethod(method)!.Invoke(null, args);

    private static MethodInfo Target(string name, params Type[] types) => typeof(Targets).GetMethod(name, types)!;

    private static int SharedLists() => AppDomain.CurrentDomain.GetAssemblies().Count(a => a.GetName().Name == "HarmonySharedState");

    [Fact]
    public void Lists_the_patches_of_every_copy_of_Harmony()
    {
        Assembly a = Load("LiveA", Patcher), b = LoadWithHarmony("LiveB"), agent = Load("LiveAgent", Patcher);
        Assembly[] plugins = [a, b, agent];
        MethodInfo both = Target("Both", typeof(int).MakeByRefType(), typeof(List<string>));
        try
        {
            Run(a, "Postfix", both);
            Run(b, "Prefix", both, 700);
            Run(agent, "Postfix", both);
            // The agent's patch is listed, but is no conflict.
            Run(a, "Postfix", Target("One"));
            Run(agent, "Prefix", Target("One"), 400);
            // Another overload.
            Run(b, "Postfix", Target("One", typeof(int)));
            Run(b, "Postfix", Target("Twice"));
            Run(a, "Postfix", Target("Twice"));

            PatchesResult r = PatchReader.Read(AppDomain.CurrentDomain.GetAssemblies(), agent, new PatchesParams { Plugin = "Live" });
            Assert.Empty(r.Unknown);
            string type = typeof(PatchReaderTests).FullName!;
            Assert.Equal(
                [$"{type}+Targets.Both(System.Int32&, System.Collections.Generic.List`1[System.String])", $"{type}+Targets.Twice()", $"{type}+Targets.One()", $"{type}+Targets.One(System.Int32)"],
                r.Methods.Select(m => m.Target));
            Assert.Equal(["high", "note", null, null], r.Methods.Select(m => m.Conflict?.Severity));
            Assert.All(r.Methods.Take(2), m => Assert.Equal(["LiveA", "LiveB"], m.Conflict!.Plugins));
            // Each copy keeps its own.
            Assert.Equal(2, SharedLists());
            Assert.Equal(2, r.Conflicts);
            Assert.All(r.Methods, m => Assert.Equal(typeof(PatchReaderTests).Assembly.GetName().Name, m.Assembly));
            Assert.Equal(new[]
            {
                new PatchEntry { Kind = "postfix", Plugin = "LiveA", Method = "P.After", Owner = "LiveA.id" },
                new PatchEntry { Kind = "prefix", Plugin = "LiveB", Method = "P.Skip", Owner = "LiveB.id", Priority = 700, CanSkip = true },
                new PatchEntry { Kind = "postfix", Plugin = "LiveAgent", Method = "P.After", Owner = "LiveAgent.id", Agent = true },
            }.OrderBy(p => p.Plugin), r.Methods[0].Patches.OrderBy(p => p.Plugin));

            // A copy nobody uses stays untouched, and is no reason for an unknown.
            LoadWithHarmony("LiveUnused");
            Assert.Empty(PatchReader.Read(AppDomain.CurrentDomain.GetAssemblies(), agent, new PatchesParams()).Unknown);
            Assert.Equal(2, SharedLists());
        }
        finally
        {
            foreach (Assembly plugin in plugins)
                Run(plugin, "Undo");
        }
        Assert.Empty(PatchReader.Read(AppDomain.CurrentDomain.GetAssemblies(), agent, new PatchesParams { Plugin = "Live" }).Methods);
    }

    // ---- stand-ins ----

    /// <summary>A stand-in for 0Harmony.dll with the given PatchProcessor.</summary>
    private static Assembly Harmony(string processor) => Load("0Harmony", $$"""
        namespace HarmonyLib
        {
            public class Patches { public List<Patch> Prefixes = new(); public List<Patch> Transpilers = new(); }
            public class Patch
            {
                public string owner = "x.id"; public int priority = 400; private string moduleGUID = "?"; private MethodInfo method;
                public Patch(MethodInfo m) { method = m; }
                public Patch(string module) { moduleGUID = module; }
                public MethodInfo PatchMethod => method ?? throw new InvalidOperationException("no such token");
            }
            public class PatchProcessor { {{processor}} }
        }
        """.Replace("using HarmonyLib;", ""));

    private static PatchesResult Read(params Assembly[] loaded) => PatchReader.Read(loaded, typeof(PatchReaderTests).Assembly, new PatchesParams());

    private const string Good = """
        public static IEnumerable<MethodBase> GetAllPatchedMethods() => new MethodBase[] { typeof(string).GetMethod("Clone"), typeof(string).GetMethod("Normalize", Type.EmptyTypes) };
        """;

    [Fact]
    public void A_copy_that_cannot_be_read_is_said_and_the_others_still_count()
    {
        Assembly good = Harmony(Good + "public static Patches GetPatchInfo(MethodBase m) => new Patches { Prefixes = { new Patch(typeof(Patches).GetMethod(\"ToString\")) } };");
        Assembly throws = Harmony("public static IEnumerable<MethodBase> GetAllPatchedMethods() => throw new Exception(\"boom\"); public static Patches GetPatchInfo(MethodBase m) => null;");
        Assembly old = Harmony("");
        PatchesResult r = Read(throws, good, old);
        Assert.Equal(2, r.Methods.Count);
        Assert.Equal(2, r.Unknown.Count);
        Assert.All(r.Unknown, u => Assert.StartsWith("0Harmony", u.Where));
        Assert.Contains("boom", r.Unknown[0].Reason);
        Assert.Contains("not a Harmony 2", r.Unknown[1].Reason);
    }

    [Fact]
    public void Copies_that_share_a_list_are_read_once()
    {
        const string State = "} internal static class HarmonySharedState { static object state;";
        Assembly first = Harmony(Good + "public static Patches GetPatchInfo(MethodBase m) => new Patches { Prefixes = { new Patch(typeof(Patches).GetMethod(\"ToString\")) } };" + State);
        Assembly second = Harmony("public static IEnumerable<MethodBase> GetAllPatchedMethods() => throw new Exception(\"not needed\"); public static Patches GetPatchInfo(MethodBase m) => null;" + State);
        Assembly shared = Load("HarmonySharedState", "public static class HarmonySharedState { public static object state; }");
        object list = new();
        foreach (Type type in new[] { first.GetType("HarmonyLib.HarmonySharedState")!, second.GetType("HarmonyLib.HarmonySharedState")!, shared.GetType("HarmonySharedState")! })
            type.GetField("state", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, list);
        PatchesResult r = Read(first, second, shared);
        Assert.Equal(2, r.Methods.Count);
        Assert.Empty(r.Unknown);

        // A list no copy can show is said.
        shared.GetType("HarmonySharedState")!.GetField("state")!.SetValue(null, new object());
        Assert.Contains(Read(first, shared).Unknown, u => u.Reason.Contains("patches are missing"));
    }

    [Fact]
    public void A_method_that_cannot_be_read_does_not_break_the_list()
    {
        PatchesResult r = Read(Harmony(Good + "public static Patches GetPatchInfo(MethodBase m) => m.Name == \"Clone\" ? throw new Exception(\"bad data\") : new Patches { Transpilers = { new Patch(typeof(Patches).GetMethod(\"ToString\")) } };"));
        Assert.Equal("System.String.Normalize()", Assert.Single(r.Methods).Target);
        var u = Assert.Single(r.Unknown);
        Assert.Equal("System.String.Clone", u.Where);
        Assert.Contains("bad data", u.Reason);
    }

    [Fact]
    public void A_patch_that_cannot_be_resolved_still_gives_its_plugin()
    {
        Assembly plugin = Load("Lost", "class C { }");
        PatchesResult r = Read(plugin, Harmony(Good
            + $"public static Patches GetPatchInfo(MethodBase m) => new Patches {{ Prefixes = {{ new Patch(m.Name == \"Clone\" ? \"{plugin.ManifestModule.ModuleVersionId}\" : \"gone\"), new Patch(typeof(Patches).GetMethod(\"ToString\")) }} }};"));
        Assert.Equal(["System.String.Clone()", "System.String.Normalize()"], r.Methods.Select(m => m.Target));
        Assert.Equal(["Lost", ""], r.Methods.Select(m => m.Patches[0].Plugin));
        // Only the one with a known plugin can be a conflict.
        Assert.Equal(1, r.Conflicts);
        Assert.Equal(["Lost", null], r.Unknown.Select(u => u.Plugin));
    }

    [Fact]
    public void A_method_whose_parameters_cannot_be_resolved_is_listed()
    {
        // Its assembly "Game" is not there.
        Assembly plugin = Load("Orphan", "public class C { public static void Use(Game.Ship ship) { } }");
        Assembly harmony = Harmony("public static MethodBase M; public static IEnumerable<MethodBase> GetAllPatchedMethods() => new[] { M }; public static Patches GetPatchInfo(MethodBase m) => new Patches { Prefixes = { new Patch(typeof(Patches).GetMethod(\"ToString\")) } };");
        harmony.GetType("HarmonyLib.PatchProcessor")!.GetField("M")!.SetValue(null, plugin.GetType("C")!.GetMethod("Use"));
        PatchesResult r = Read(harmony);
        Assert.Equal("C.Use(?)", Assert.Single(r.Methods).Target);
        Assert.Contains("parameter types", Assert.Single(r.Unknown).Reason);
    }

    // ---- rules ----

    private static PatchEntry Patch(string plugin, string kind, bool canSkip = false, bool agent = false) => new() { Plugin = plugin, Kind = kind, CanSkip = canSkip, Agent = agent };

    [Fact]
    public void The_agent_and_unknown_plugins_are_no_conflict()
    {
        Assert.Null(PatchRules.Check([Patch("A", "postfix"), Patch("Agent", "prefix", canSkip: true, agent: true)]));
        Assert.Null(PatchRules.Check([Patch("A", "postfix"), Patch("", "prefix")]));
        Assert.Null(PatchRules.Check([Patch("A", "postfix"), Patch("a", "prefix")]));
        // Nor does the agent make one worse.
        Assert.Equal("note", PatchRules.Check([Patch("A", "postfix"), Patch("B", "postfix"), Patch("Agent", "transpiler", agent: true)])!.Severity);
    }

    [Fact]
    public void Conflicts_come_first_the_worst_on_top()
    {
        PatchedMethod Of(string target, params PatchEntry[] patches) => new() { Target = target, Patches = [.. patches] };
        var r = PatchRules.Result(
        [
            Of("a", Patch("A", "prefix")),
            Of("b", Patch("A", "prefix"), Patch("B", "prefix")),
            Of("c", Patch("A", "transpiler"), Patch("B", "prefix")),
            Of("d", Patch("A", "prefix", canSkip: true), Patch("B", "prefix")),
        ], [], new PatchesParams());
        Assert.Equal(["d", "c", "b", "a"], r.Methods.Select(m => m.Target));
        Assert.Equal(3, r.Conflicts);
    }
}

/// <summary>se2test patches: arguments, exit codes, and the call to the agent.</summary>
public sealed class PatchCommandTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("se2t-patches-").FullName;
    private readonly RpcServer _server = new();
    private PatchesParams? _asked;
    private PatchesResult _answer = new();
    private string EndpointPath => Path.Combine(_folder, "agent.json");

    public PatchCommandTests()
    {
        _server.Register(Methods.PluginsPatches, (req, _) =>
        {
            _asked = req.ParamsAs<PatchesParams>();
            return Task.FromResult<object?>(_answer);
        });
        _server.Start(ClientTests.FreePort(), attempts: 100);
        EndpointFile.Write(new EndpointInfo { Port = _server.Port, Token = _server.Token, Pid = Environment.ProcessId }, EndpointPath);
    }

    public void Dispose()
    {
        _server.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private string Plugin(string name, string method)
    {
        string path = Path.Combine(_folder, name + ".dll");
        File.WriteAllBytes(path, TestPlugins.Compile(name, $"[HarmonyPatch(typeof(Game.Ship), \"{method}\")] class P {{ static void Prefix() {{ }} }}"));
        return path;
    }

    [Fact]
    public void Arguments()
    {
        string a = Plugin("A", "Fly");
        var args = CommandLine.Parse("patches", "--dll", a, "--conflicts", "--dll", a.ToUpperInvariant(), "--plugin", "My");
        Assert.Equal(new PatchesParams { Plugin = "My", ConflictsOnly = true }, PatchArgs.Filter(args));
        Assert.Equal([a], PatchArgs.Files(args));
        Assert.Empty(PatchArgs.Files(CommandLine.Parse("patches")));
        Assert.Contains("does not exist", Assert.Throws<FormatException>(() => PatchArgs.Files(CommandLine.Parse("patches", "--dll", "none.dll"))).Message);
        Assert.Throws<FormatException>(() => CommandLine.Parse("patches", "--dll"));
        Assert.Throws<FormatException>(() => CommandLine.Parse("patches", a));
    }

    [Fact]
    public async Task Files_need_no_game_and_conflicts_exit_with_1()
    {
        string a = Plugin("A", "Fly"), b = Plugin("B", "Fly"), c = Plugin("C", "Load");
        string[] noGame = ["--endpoint", "no-such-file.json"];
        Assert.Equal(0, await Program.Main(["patches", "--dll", a, "--dll", b, .. noGame]));
        Assert.Equal(1, await Program.Main(["patches", "--dll", a, "--dll", b, "--conflicts", .. noGame]));
        Assert.Equal(1, await Program.Main(["patches", "--dll", a, "--dll", b, "--conflicts", "--json", .. noGame]));
        Assert.Equal(0, await Program.Main(["patches", "--dll", a, "--dll", c, "--conflicts", .. noGame]));
        Assert.Equal(2, await Program.Main(["patches", "--dll", "none.dll", .. noGame]));
        // Nothing is known about a file that can't be read, so 0 would be a lie.
        string bad = Path.Combine(_folder, "bad.dll");
        File.WriteAllText(bad, "no dll");
        Assert.Equal(1, await Program.Main(["patches", "--dll", bad, "--conflicts", .. noGame]));
        Assert.Equal(1, await Program.Main(["patches", "--dll", a, "--dll", bad, "--conflicts", "--plugin", "A", .. noGame]));
        Assert.Equal(1, await Program.Main(["patches", "--dll", bad, "--json", .. noGame]));
        Assert.Null(_asked);
    }

    [Fact]
    public async Task Without_files_it_asks_the_game()
    {
        Assert.Equal(0, await Program.Main(["patches", "--endpoint", EndpointPath]));
        Assert.Equal(new PatchesParams(), _asked);
        _answer = new PatchesResult { Conflicts = 1, Methods = { new PatchedMethod { Target = "T.M()", Conflict = new PatchConflict() } }, Unknown = { new PatchUnknown { Where = "x", Reason = "y" } } };
        Assert.Equal(0, await Program.Main(["patches", "--endpoint", EndpointPath]));
        Assert.Equal(1, await Program.Main(["patches", "--conflicts", "--plugin", "A", "--endpoint", EndpointPath]));
        Assert.Equal(new PatchesParams { Plugin = "A", ConflictsOnly = true }, _asked);
    }
}
