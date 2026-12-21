using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SE2.TestFramework.Inspect;
using Xunit;

namespace SE2.TestFramework.Protocol.Tests;

/// <summary>Compiles small assemblies: a stand-in for the game, and plugins that patch it.</summary>
internal static class TestPlugins
{
    private const string Usings = "using System; using System.Collections.Generic; using System.Linq; using System.Reflection; using HarmonyLib;\n";

    private static readonly List<MetadataReference> Libraries = [.. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator).Where(File.Exists).Select(f => MetadataReference.CreateFromFile(f))];

    /// <summary>What the plugins patch. Never given to the reader, as in real life.</summary>
    private const string GameSource = """
        namespace Game
        {
            public class Ship
            {
                public Ship() { } public Ship(int size) { } static Ship() { }
                public void Fly() { }
                public void Turn(int angle) { } public void Turn(string name) { } public void Turn(ref int angle, float[] all) { }
                public void Load(List<Dictionary<string, int>> items, int[,] grid) { }
                public float Speed { get; set; }
                public int this[int index] { get => 0; set { } }
                public IEnumerable<int> Parts() { yield return 1; }
                public event Action Landed { add { } remove { } }
                public class Engine { public void Start() { } }
            }
            public class Box<T> { public void Put(T item) { } }
        }
        """;

    private static readonly Lazy<byte[]> Game = new(() => Compile("Game", GameSource, Libraries, null));

    /// <summary>With <paramref name="harmony"/> it uses that copy of Harmony, not the tests' own.</summary>
    public static byte[] Compile(string name, string source, byte[]? harmony = null) => Compile(name, source,
        harmony == null ? Libraries : Libraries.Where(l => Path.GetFileName(l.Display) != "0Harmony.dll").Append(MetadataReference.CreateFromImage(harmony)), Game.Value);

    private static byte[] Compile(string name, string source, IEnumerable<MetadataReference> libraries, byte[]? game)
    {
        var compilation = CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(Usings + source)],
            game == null ? libraries : libraries.Append(MetadataReference.CreateFromImage(game)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release, allowUnsafe: true));
        using var image = new MemoryStream();
        var result = compilation.Emit(image);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        return image.ToArray();
    }
}

/// <summary>se2test patches --dll: plugin files are read, never loaded.</summary>
public sealed class PatchFileTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("se2t-patches-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Plugin(string name, string source) => Write(name + ".dll", TestPlugins.Compile(name, source));

    private string Write(string name, byte[] bytes)
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private PatchesResult Read(string source) => PatchInspector.Read([Plugin("A", source)]);

    /// <summary>Two plugins, each with one patch class.</summary>
    private PatchesResult Two(string a, string b) => PatchInspector.Read([Plugin("A", a), Plugin("B", b)]);

    private static string Class(string attributes, string method = "static void Postfix() { }") => $"{attributes} class P {{ {method} }}";

    // ---- attributes ----

    [Theory]
    [InlineData("[HarmonyPatch(typeof(Game.Ship), \"Fly\")]", "Game.Ship.Fly")]
    [InlineData("[HarmonyPatch(typeof(Game.Ship))] [HarmonyPatch(\"Fly\")]", "Game.Ship.Fly")]
    [InlineData("[HarmonyPatch(\"Game.Ship\", \"Fly\")]", "Game.Ship.Fly")]
    [InlineData("[HarmonyPatch(\"Game.Ship, Game\", \"Fly\")]", "Game.Ship.Fly")]
    [InlineData("[HarmonyPatch(typeof(Game.Ship.Engine), \"Start\")]", "Game.Ship+Engine.Start")]
    [InlineData("[HarmonyPatch(typeof(Game.Ship), \"Turn\", typeof(int))]", "Game.Ship.Turn(System.Int32)")]
    [InlineData("[HarmonyPatch(typeof(Game.Ship), \"Turn\")] [HarmonyPatch(new[] { typeof(string) })]", "Game.Ship.Turn(System.String)")]
    [InlineData("[HarmonyPatch(typeof(Game.Ship), \"Fly\", new Type[0])]", "Game.Ship.Fly()")]
    [InlineData("[HarmonyPatch(typeof(Game.Ship), \"Turn\", new[] { typeof(int), typeof(float[]) }, new[] { ArgumentType.Ref, ArgumentType.Normal })]",
        "Game.Ship.Turn(System.Int32&, System.Single[])")]
    [InlineData("[HarmonyPatch(typeof(Game.Ship), \"Load\", typeof(List<Dictionary<string, int>>), typeof(int[,]))]",
        "Game.Ship.Load(System.Collections.Generic.List`1[System.Collections.Generic.Dictionary`2[System.String, System.Int32]], System.Int32[,])")]
    [InlineData("[HarmonyPatch(typeof(Game.Box<int>), \"Put\")]", "Game.Box`1[System.Int32].Put")]
    [InlineData("[HarmonyPatch(typeof(Game.Ship), \"Speed\", MethodType.Getter)]", "Game.Ship.get_Speed()")]
    [InlineData("[HarmonyPatch(typeof(Game.Ship), \"Speed\", MethodType.Setter)]", "Game.Ship.set_Speed")]
    [InlineData("[HarmonyPatch(\"Game.Ship\", \"Speed\", MethodType.Getter)]", "Game.Ship.get_Speed()")]
    [InlineData("[HarmonyPatch(typeof(Game.Ship), MethodType.Getter, typeof(int))]", "Game.Ship.get_Item(System.Int32)")]
    [InlineData("[HarmonyPatch(typeof(Game.Ship), MethodType.Constructor)]", "Game.Ship..ctor()")]
    [InlineData("[HarmonyPatch(typeof(Game.Ship), MethodType.Constructor, typeof(int))]", "Game.Ship..ctor(System.Int32)")]
    [InlineData("[HarmonyPatch(typeof(Game.Ship), MethodType.StaticConstructor)]", "Game.Ship..cctor()")]
    [InlineData("[HarmonyPatch(typeof(Game.Ship), \"Parts\", MethodType.Enumerator)]", "Game.Ship.Parts (its MoveNext)")]
    public void Every_attribute_form(string attributes, string target)
    {
        var r = Read(Class(attributes));
        Assert.Empty(r.Unknown);
        var m = Assert.Single(r.Methods);
        Assert.Equal(target, m.Target);
        Assert.Equal(new PatchEntry { Kind = PatchKinds.Postfix, Plugin = "A", Method = "P.Postfix" }, Assert.Single(m.Patches));
    }

    [Fact]
    public void Attributes_on_the_methods_add_to_those_of_the_class()
    {
        var r = Read("""
            [HarmonyPatch(typeof(Game.Ship))] [HarmonyPriority(500)]
            static class Outer
            {
                [HarmonyPrefix, HarmonyPatch("Fly")] static bool One() => true;
                [HarmonyPatch("Fly"), HarmonyPostfix, HarmonyPriority(Priority.First)] static void Two() { }
                [HarmonyPatch("Turn", typeof(int))] static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) => code;
                [HarmonyFinalizer, HarmonyPatch(nameof(Game.Ship.Speed), MethodType.Getter)] static Exception Four() => null;
                [HarmonyReversePatch, HarmonyPatch("Fly")] static void Original(Game.Ship s) { }
                static void Helper() { }
            }
            class Owner { static Harmony H = new Harmony("my.id"); }
            """);
        Assert.Empty(r.Unknown);
        Assert.Equal(["Game.Ship.Fly", "Game.Ship.Turn(System.Int32)", "Game.Ship.get_Speed()"], r.Methods.Select(m => m.Target));
        Assert.Equal(
        [
            new PatchEntry { Kind = "prefix", Plugin = "A", Method = "Outer.One", CanSkip = true, Priority = 500, Owner = "my.id" },
            new PatchEntry { Kind = "postfix", Plugin = "A", Method = "Outer.Two", Priority = 800, Owner = "my.id" },
        ], r.Methods[0].Patches);
        Assert.Equal(["transpiler", "finalizer"], r.Methods.Skip(1).Select(m => Assert.Single(m.Patches).Kind));
    }

    [Fact]
    public void Base_classes_give_their_attributes() =>
        Assert.Equal("Game.Ship.Fly", Assert.Single(Read("""
            [HarmonyPatch(typeof(Game.Ship))] abstract class Base { }
            [HarmonyPatch("Fly")] class P : Base { static void Prefix() { } }
            """).Methods).Target);

    [Theory]
    [InlineData("[HarmonyPatch] class P { static MethodBase TargetMethod() => AccessTools.Method(typeof(Game.Ship), \"Fly\"); static void Prefix() { } }",
        "P.TargetMethod", "The target of its prefix is decided at run time. It looks like Game.Ship.Fly.")]
    [InlineData("[HarmonyPatch] class P { static IEnumerable<MethodBase> TargetMethods() { yield return null; } static void Postfix() { } }", "P.TargetMethods", "decided at run time")]
    [InlineData("[HarmonyPatch] class P { [HarmonyTargetMethod] static MethodBase Find() => null; static void Postfix() { } }", "P.Find", "decided at run time")]
    [InlineData("[HarmonyPatch(typeof(Game.Ship)), HarmonyPatchAll] class P { static void Postfix() { } }", "P", "every method of Game.Ship")]
    [InlineData("[HarmonyPatch(typeof(Game.Ship))] class P { static void Postfix() { } }", "P.Postfix", "name no method of Game.Ship")]
    [InlineData("[HarmonyPatch(\"Fly\")] class P { static void Postfix() { } }", "P.Postfix", "name no class")]
    [InlineData("class P { [HarmonyPatch(typeof(Game.Ship), \"Fly\")] static void Postfix() { } }", "P.Postfix", "PatchAll skips it")]
    [InlineData("[HarmonyPatch(typeof(Game.Ship))] class P { [HarmonyPatch(\"Fly\")] static void Fly() { } }", "P.Fly", "Harmony ignores it")]
    [InlineData("class My : HarmonyPatch { public My() : base(typeof(Game.Ship), \"Fly\") { } } [My] class P { static void Postfix() { } }", "P.Postfix", "plugin's own")]
    public void What_attributes_leave_open_is_unknown(string source, string where, string reason)
    {
        var r = Read(source);
        Assert.Empty(r.Methods);
        var u = Assert.Single(r.Unknown);
        Assert.Equal(("A", where), (u.Plugin, u.Where));
        Assert.Contains(reason, u.Reason);
    }

    [Fact]
    public void A_prepare_method_is_noted() =>
        Assert.Contains("Prepare", Read(Class("[HarmonyPatch(typeof(Game.Ship), \"Fly\")]", "static bool Prepare() => true; static void Postfix() { }")).Methods[0].Patches[0].Note);

    // ---- calls ----

    private const string Hooks = "static class Hooks { public static bool Skip() => false; public static void After() { } [HarmonyPriority(200)] public static void Late() { } }\n";

    private static string Calls(string code, string members = "") =>
        $"{Hooks} class M {{ {members} void Run(string parameter, bool flag) {{ var h = new Harmony(\"a.id\"); {code} }} }}";

    [Theory]
    [InlineData("AccessTools.Method(typeof(Game.Ship), \"Fly\")", "Game.Ship.Fly")]
    [InlineData("AccessTools.Method(\"Game.Ship:Fly\")", "Game.Ship.Fly")]
    [InlineData("AccessTools.DeclaredMethod(typeof(Game.Ship), \"Turn\", new[] { typeof(int) })", "Game.Ship.Turn(System.Int32)")]
    [InlineData("AccessTools.Method(typeof(Game.Ship), \"Turn\", new[] { typeof(int).MakeByRefType(), typeof(float[]) })", "Game.Ship.Turn(System.Int32&, System.Single[])")]
    [InlineData("AccessTools.Method(AccessTools.TypeByName(\"Game.Ship\"), \"Fly\")", "Game.Ship.Fly")]
    [InlineData("AccessTools.PropertyGetter(typeof(Game.Ship), \"Speed\")", "Game.Ship.get_Speed()")]
    [InlineData("AccessTools.Property(typeof(Game.Ship), \"Speed\").SetMethod", "Game.Ship.set_Speed")]
    [InlineData("AccessTools.Constructor(typeof(Game.Ship), new[] { typeof(int) })", "Game.Ship..ctor(System.Int32)")]
    [InlineData("AccessTools.Constructor(typeof(Game.Ship))", "Game.Ship..ctor()")]
    [InlineData("AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(Game.Ship), \"Parts\"))", "Game.Ship.Parts (its MoveNext)")]
    [InlineData("typeof(Game.Ship).GetMethod(\"Fly\", BindingFlags.Instance | BindingFlags.Public)", "Game.Ship.Fly")]
    [InlineData("typeof(Game.Ship).GetMethod(\"Turn\", new[] { typeof(string) })", "Game.Ship.Turn(System.String)")]
    [InlineData("typeof(Game.Ship).GetMethod(\"Fly\", Type.EmptyTypes)", "Game.Ship.Fly()")]
    [InlineData("Type.GetType(\"Game.Ship+Engine, Game\").GetMethod(\"Start\")", "Game.Ship+Engine.Start")]
    [InlineData("typeof(Game.Ship).Assembly.GetType(\"Game.Ship\").GetMethod(\"Fly\")", "Game.Ship.Fly")]
    [InlineData("SymbolExtensions.GetMethodInfo(() => new Game.Ship().Turn(1))", "Game.Ship.Turn(System.Int32)")]
    [InlineData("Target", "Game.Ship.Fly")]
    [InlineData("Find()", "Game.Ship.Fly")]
    [InlineData("AccessTools.Method(typeof(Game.Ship), \"Fly\") ?? throw new Exception()", "Game.Ship.Fly")]
    public void Every_way_to_name_the_original(string original, string target)
    {
        var r = Read(Calls($"var original = {original}; h.Patch(original, postfix: new HarmonyMethod(typeof(Hooks), \"After\"));",
            "static readonly MethodInfo Target = AccessTools.Method(typeof(Game.Ship), \"Fly\"); static MethodInfo Find() => Target;"));
        Assert.Empty(r.Unknown);
        var m = Assert.Single(r.Methods);
        Assert.Equal(target, m.Target);
        Assert.Equal(new PatchEntry { Kind = PatchKinds.Postfix, Plugin = "A", Method = "Hooks.After", Owner = "a.id" }, Assert.Single(m.Patches));
    }

    [Theory]
    [InlineData("h.Patch(o, new HarmonyMethod(typeof(Hooks), nameof(Hooks.Skip)));", "prefix", "Skip", 400)]
    [InlineData("h.Patch(o, prefix: new HarmonyMethod(typeof(Hooks).GetMethod(\"Skip\")) { priority = 700 });", "prefix", "Skip", 700)]
    [InlineData("h.Patch(o, new HarmonyMethod(AccessTools.Method(typeof(Hooks), \"Skip\"), 100));", "prefix", "Skip", 100)]
    [InlineData("h.Patch(o, finalizer: new HarmonyMethod(((Action)Hooks.After).Method));", "finalizer", "After", 400)]
    [InlineData("h.Patch(o, postfix: new HarmonyMethod(typeof(Hooks), \"Late\"));", "postfix", "Late", 200)]
    [InlineData("h.CreateProcessor(o).AddTranspiler(typeof(Hooks).GetMethod(\"After\")).Patch();", "transpiler", "After", 400)]
    [InlineData("try { h.Patch(o, new HarmonyMethod(typeof(Hooks), \"Skip\")); } catch (Exception e) { Console.WriteLine(e); } finally { Console.WriteLine(); }", "prefix", "Skip", 400)]
    [InlineData("Action later = () => { if (flag) h.Patch(o, new HarmonyMethod(typeof(Hooks), \"Skip\")); }; later();", "prefix", "Skip", 400)]
    public void Every_way_to_name_the_patch(string code, string kind, string method, int priority)
    {
        var r = Read(Calls("var o = AccessTools.Method(typeof(Game.Ship), \"Fly\"); " + code));
        Assert.Empty(r.Unknown);
        Assert.Equal(new PatchEntry { Kind = kind, Plugin = "A", Method = "Hooks." + method, Priority = priority, CanSkip = method == "Skip", Owner = "a.id" },
            Assert.Single(Assert.Single(r.Methods).Patches));
    }

    [Theory]
    [InlineData("h.Patch(AccessTools.Method(typeof(Game.Ship), parameter), postfix: new HarmonyMethod(typeof(Hooks), \"After\"));", "postfix Hooks.After isn't constant")]
    [InlineData("h.Patch(AccessTools.Method(typeof(Game.Ship), flag ? \"Fly\" : \"Turn\"), postfix: new HarmonyMethod(typeof(Hooks), \"After\"));", "isn't constant")]
    [InlineData("foreach (var name in new[] { \"Fly\", \"Turn\" }) h.Patch(AccessTools.Method(typeof(Game.Ship), name), postfix: new HarmonyMethod(typeof(Hooks), \"After\"));", "isn't constant")]
    [InlineData("var n = \"Fly\"; for (int i = 0; i < 2; i++) { h.Patch(AccessTools.Method(typeof(Game.Ship), n), postfix: new HarmonyMethod(typeof(Hooks), \"After\")); n = \"Turn\"; }", "isn't constant")]
    [InlineData("h.Patch(AccessTools.Method(typeof(Game.Ship), \"Fly\"), postfix: flag ? new HarmonyMethod(typeof(Hooks), \"After\") : null);", "Game.Ship.Fly, but which postfix isn't constant")]
    public void What_the_code_leaves_open_is_unknown(string code, string reason)
    {
        var r = Read(Calls(code));
        Assert.Empty(r.Methods);
        var u = Assert.Single(r.Unknown);
        Assert.Equal("M.Run", u.Where);
        Assert.Contains(reason, u.Reason);
    }

    [Theory]
    [InlineData("abstract class B { protected virtual string Name => \"Fly\"; IN }", "class C : B { protected override string Name => \"Turn\"; }", false)]
    [InlineData("abstract class B { protected virtual string Name => \"Fly\"; IN }", "class C : B { } class D : C { protected sealed override string Name => \"Turn\"; }", false)]
    [InlineData("interface B { string Name => \"Fly\"; IN }", "class C : B { string B.Name => \"Turn\"; }", false)]
    [InlineData("interface B { string Name => \"Fly\"; IN }", "class C : B { public string Name => \"Turn\"; }", false)]
    [InlineData("abstract class B { protected virtual string Name => \"Fly\"; IN }", "class C : B { protected new string Name => \"Turn\"; }", true)]
    [InlineData("abstract class B { protected virtual string Name => \"Fly\"; IN }", "class C : B { } class D { protected virtual string Name => \"Turn\"; }", true)]
    [InlineData("class B { string Name => \"Fly\"; IN }", "class C : B { string Name => \"Turn\"; }", true)]
    public void An_overridden_name_is_unknown(string shared, string rest, bool known)
    {
        string install = "public void Run() { new Harmony(\"a.id\").Patch(AccessTools.Method(typeof(Game.Ship), Name), postfix: new HarmonyMethod(typeof(Hooks), \"After\")); }";
        var r = Read($"{Hooks} {shared.Replace("IN", install)} {rest}");
        if (known)
        {
            Assert.Empty(r.Unknown);
            Assert.Equal("Game.Ship.Fly", Assert.Single(r.Methods).Target);
            return;
        }
        Assert.Empty(r.Methods);
        Assert.Contains("isn't constant", Assert.Single(r.Unknown).Reason);
    }

    [Fact]
    public void An_overridden_method_without_a_result_leaves_the_code_readable()
    {
        var r = Read(Hooks + " class A { public virtual void Stop() { } } class B : A { public override void Stop() { } }"
            + " class P { void Run(A a) { if (a != null) a.Stop(); new Harmony(\"a.id\").Patch(AccessTools.Method(typeof(Game.Ship), \"Fly\"), postfix: new HarmonyMethod(typeof(Hooks), \"After\")); } }");
        Assert.Empty(r.Unknown);
        Assert.Equal("Game.Ship.Fly", Assert.Single(r.Methods).Target);
    }

    [Fact]
    public void An_overload_picked_at_run_time_is_listed_but_no_conflict()
    {
        string picked = Calls("h.Patch(typeof(Game.Ship).GetMethod(\"Turn\", new[] { Type.GetType(parameter) }), new HarmonyMethod(typeof(Hooks), \"Skip\"));");
        var r = Two(picked, Class("[HarmonyPatch(typeof(Game.Ship), \"Turn\", typeof(int))]"));
        Assert.Equal(["Game.Ship.Turn(?)", "Game.Ship.Turn(System.Int32)"], r.Methods.Select(m => m.Target).Order(StringComparer.Ordinal));
        Assert.Equal(0, r.Conflicts);
        Assert.Contains("Which overload of Game.Ship.Turn", Assert.Single(r.Unknown).Reason);
    }

    // ---- SE2Core ----

    /// <summary>The outside of SE2Core's Feature.cs.</summary>
    private const string Core = """
        namespace SE2Core
        {
            internal sealed class Feature
            {
                public static Feature Define(string name, Action<Feature> declare, params Feature[] dependsOn) => null;
                public void Prefix(Type target, string method, Type hooks, string patch, Type[] args = null, Func<MethodBase, bool> pick = null, bool allOverloads = false) => Apply(null, null);
                public void Prefix(string targetType, string method, Type hooks, string patch, Type[] args = null, Func<MethodBase, bool> pick = null, bool allOverloads = false) { }
                public void Postfix(Type target, string method, Type hooks, string patch, Type[] args = null, Func<MethodBase, bool> pick = null, bool allOverloads = false) { }
                public void Postfix(string targetType, string method, Type hooks, string patch, Type[] args = null, Func<MethodBase, bool> pick = null, bool allOverloads = false) { }
                private static void Apply(Harmony h, MethodBase m) => h.Patch(m, new HarmonyMethod(typeof(Feature), "Guard"));
                private static Exception Guard(Exception __exception) => null;
            }
        }
        """;

    private static string Features(string code) => $"{Core} {Hooks} static class D {{ static void Declare() {{ SE2Core.Feature.Define(\"X\", f => {{ {code} }}); }} }}";

    [Theory]
    [InlineData("f.Prefix(typeof(Game.Ship), \"Fly\", typeof(Hooks), nameof(Hooks.Skip));", "Game.Ship.Fly")]
    [InlineData("f.Prefix(\"Game.Ship\", \"Fly\", typeof(Hooks), nameof(Hooks.Skip));", "Game.Ship.Fly")]
    [InlineData("f.Prefix(typeof(Game.Ship), \"Turn\", typeof(Hooks), nameof(Hooks.Skip), args: [typeof(int)]);", "Game.Ship.Turn(System.Int32)")]
    [InlineData("f.Prefix(typeof(Game.Ship), \".ctor\", typeof(Hooks), nameof(Hooks.Skip), allOverloads: true);", "Game.Ship..ctor")]
    [InlineData("f.Prefix(\"Game.Ship|Game.OldShip\", \"Fly\", typeof(Hooks), nameof(Hooks.Skip));", "Game.OldShip.Fly", "Game.Ship.Fly")]
    [InlineData("f.Prefix(typeof(Game.Ship), \"Fly|FlyOld\", typeof(Hooks), nameof(Hooks.Skip));", "Game.Ship.Fly", "Game.Ship.FlyOld")]
    public void Features_of_SE2Core(string code, params string[] targets)
    {
        var r = Read(Features(code));
        Assert.Empty(r.Unknown);
        Assert.Equal(targets, r.Methods.Select(m => m.Target));
        Assert.All(r.Methods, m => Assert.Equal([("prefix", "Hooks.Skip", true), ("finalizer", "SE2Core.Feature.Guard", false)], m.Patches.Select(p => (p.Kind, p.Method, p.CanSkip))));
        Assert.All(r.Methods, m => Assert.Equal(targets.Length > 1 || code.Contains("allOverloads"), m.Patches[0].Note != null));
    }

    [Fact]
    public void A_feature_that_picks_an_overload_is_unknown()
    {
        var r = Read(Features("f.Postfix(typeof(Game.Ship), \"Turn\", typeof(Hooks), nameof(Hooks.After), pick: m => m.IsPublic);"));
        Assert.Equal("Game.Ship.Turn(?)", Assert.Single(r.Methods).Target);
        Assert.Equal("D.Declare", Assert.Single(r.Unknown).Where);
    }

    // ---- conflicts ----

    private const string Fly = "[HarmonyPatch(typeof(Game.Ship), \"Fly\")]";
    private const string Rewrite = "static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> c) => c;";

    [Theory]
    [InlineData("static bool Prefix() => true;", "static void Postfix() { }", "high")]
    [InlineData("static bool Prefix() => true;", Rewrite, "high")]
    [InlineData(Rewrite, Rewrite, "medium")]
    [InlineData(Rewrite, "static void Prefix() { }", "medium")]
    [InlineData("static void Prefix() { }", "static void Postfix() { }", "note")]
    public void Two_plugins_with_the_same_target(string a, string b, string severity)
    {
        var m = Assert.Single(Two(Class(Fly, a), Class(Fly, b)).Methods);
        Assert.Equal(severity, m.Conflict!.Severity);
        Assert.Equal(["A", "B"], m.Conflict.Plugins);
        Assert.Equal("Game", m.Assembly);
    }

    [Theory]
    [InlineData("[HarmonyPatch(\"Game.Ship\", \"Fly\")]")]
    [InlineData("[HarmonyPatch(typeof(Game.Ship), \"Fly\", new Type[0])]")]
    public void Different_forms_of_the_same_target_meet(string other) => Assert.Equal(1, Two(Class(Fly), Class(other)).Conflicts);

    [Fact]
    public void Attributes_calls_and_features_meet()
    {
        var r = PatchInspector.Read(
        [
            Plugin("A", Class(Fly)),
            Plugin("B", Calls("h.Patch(AccessTools.Method(\"Game.Ship:Fly\"), postfix: new HarmonyMethod(typeof(Hooks), \"After\"));")),
            Plugin("C", Features("f.Prefix(typeof(Game.Ship), \"Fly\", typeof(Hooks), nameof(Hooks.Skip));")),
        ]);
        Assert.Equal(["A", "B", "C"], Assert.Single(r.Methods).Conflict!.Plugins);
    }

    [Theory]
    [InlineData("[HarmonyPatch(typeof(Game.Ship), \"Turn\", typeof(int))]", "[HarmonyPatch(typeof(Game.Ship), \"Turn\", typeof(string))]")]
    [InlineData("[HarmonyPatch(typeof(Game.Ship), MethodType.Constructor)]", "[HarmonyPatch(typeof(Game.Ship), MethodType.Constructor, typeof(int))]")]
    [InlineData("[HarmonyPatch(typeof(Game.Ship), \"Speed\", MethodType.Getter)]", "[HarmonyPatch(typeof(Game.Ship), \"Speed\", MethodType.Setter)]")]
    [InlineData("[HarmonyPatch(typeof(Game.Ship), \"Parts\", MethodType.Enumerator)]", "[HarmonyPatch(typeof(Game.Ship), \"Parts\")]")]
    [InlineData("[HarmonyPatch(typeof(Game.Box<int>), \"Put\")]", "[HarmonyPatch(typeof(Game.Box<string>), \"Put\")]")]
    public void Overloads_are_no_conflict(string a, string b)
    {
        var r = Two(Class(a), Class(b));
        Assert.Equal(2, r.Methods.Count);
        Assert.Equal(0, r.Conflicts);
    }

    [Fact]
    public void Types_with_the_same_name_in_two_plugins_are_not_the_same()
    {
        string own = "class Own { public void Go() { } } [HarmonyPatch(typeof(Own), \"Go\")] class P { static void Postfix() { } }";
        var r = Two(own, own);
        Assert.Equal(["A", "B"], r.Methods.Select(m => m.Assembly));
        Assert.Equal(0, r.Conflicts);
    }

    [Fact]
    public void The_agent_is_no_conflict()
    {
        var r = PatchInspector.Read([Plugin("A", Class(Fly)), Plugin("SE2.TestFramework.Agent", Class(Fly))]);
        Assert.Equal([false, true], Assert.Single(r.Methods).Patches.Select(p => p.Agent));
        Assert.Equal(0, r.Conflicts);
    }

    [Fact]
    public void One_plugin_alone_is_no_conflict() =>
        Assert.Equal(0, Read($"{Class(Fly, "static bool Prefix() => true;")} {Class(Fly).Replace("class P", "class Q")}").Conflicts);

    [Fact]
    public void Filters_by_plugin_and_conflict()
    {
        string turn = Class("[HarmonyPatch(typeof(Game.Ship), \"Turn\", typeof(int))]").Replace("class P", "class Q");
        string[] files = [Plugin("Alpha", Class(Fly) + turn), Plugin("Beta", Class(Fly) + "class M { void R(string s) { new Harmony(s).Patch(null, new HarmonyMethod(typeof(M), s)); } }")];
        Assert.Equal(2, PatchInspector.Read(files).Methods.Count);
        Assert.Single(PatchInspector.Read(files, new PatchesParams { ConflictsOnly = true }).Methods);
        var beta = PatchInspector.Read(files, new PatchesParams { Plugin = "beta" });
        Assert.Equal((1, 1, 1), (beta.Methods.Count, beta.Conflicts, beta.Unknown.Count));
        Assert.Empty(PatchInspector.Read(files, new PatchesParams { Plugin = "alpha" }).Unknown);
    }

    // ---- files ----

    [Fact]
    public void Broken_and_native_files_are_unknown_and_the_rest_is_still_read()
    {
        byte[] good = TestPlugins.Compile("Good", Class(Fly));
        var damaged = (byte[])good.Clone();
        Array.Fill(damaged, (byte)0xFF, damaged.Length / 2, damaged.Length / 4);
        string[] bad =
        [
            Path.Combine(Environment.SystemDirectory, "kernel32.dll"), Write("empty.dll", []), Write("text.dll", "not a dll"u8.ToArray()),
            Write("cut.dll", good[..(good.Length / 2)]), Write("damaged.dll", damaged),
        ];
        var r = PatchInspector.Read([.. bad, Write("Good.dll", good)]);
        Assert.Equal("Game.Ship.Fly", Assert.Single(r.Methods).Target);
        Assert.Equal(bad, r.Unknown.Select(u => u.Where).Intersect(bad));
    }

    [Fact]
    public void Two_files_with_one_name_are_reported()
    {
        string first = Plugin("Same", Class(Fly));
        var r = PatchInspector.Read([first, Write("copy.dll", File.ReadAllBytes(first))]);
        Assert.Equal(0, r.Conflicts);
        Assert.Contains("same assembly name", Assert.Single(r.Unknown).Reason);
    }

    [Fact]
    public void Files_are_never_loaded_and_not_locked()
    {
        string file = Plugin("NeverLoaded", Class(Fly));
        PatchInspector.Read([file]);
        Assert.DoesNotContain(AppDomain.CurrentDomain.GetAssemblies(), a => a.GetName().Name is "NeverLoaded" or "Game");
        File.Delete(file);
    }
}
