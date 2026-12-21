using System.Text;
using System.Text.Json;
using SE2.TestFramework.Mods;
using SE2.TestFramework.Sdk;
using Xunit;
using Xunit.Sdk;

namespace SE2.TestFramework.Protocol.Tests;

/// <summary>A test that reads the installed game's files. Skipped where the game isn't installed.</summary>
public sealed class GameFactAttribute : FactAttribute
{
    public static readonly string? Game = GameFolder.Find();

    public GameFactAttribute()
    {
        if (Game == null)
            Skip = "Space Engineers 2 is not installed here.";
    }
}

public sealed class ModLintTests : IDisposable
{
    private const string ItemA = "aaaaaaaa-0000-4000-8000-000000000001";
    private const string ItemB = "aaaaaaaa-0000-4000-8000-000000000002";
    private const string BlockA = "aaaaaaaa-0000-4000-8000-000000000003";
    private const string Texture = "aaaaaaaa-0000-4000-8000-000000000004";
    private const string Nothing = "aaaaaaaa-0000-4000-8000-0000000000ff";
    private const string GameItem = "bbbbbbbb-0000-4000-8000-000000000001";
    private const string GameTexture = "bbbbbbbb-0000-4000-8000-000000000002";
    private const string GameBlock = "bbbbbbbb-0000-4000-8000-000000000003";

    private const string ItemType = "Keen.Game2.Simulation.WorldObjects.Items.ItemDefinitionObjectBuilder";
    private const string BlockType = "Keen.Game2.Simulation.WorldObjects.CubeBlocks.CubeBlockDefinitionObjectBuilder";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "se2-modlint-" + Guid.NewGuid().ToString("N"));

    private string Mod => Path.Combine(_root, "MyMod");

    public ModLintTests()
    {
        Write("MyMod.vrgproj", Project());
        // What the editor's build leaves behind; its content doesn't matter here.
        Write(@"Content\definitionsets.vrb", "");
        Write(@"Content\contentcache.vrb", "");
    }

    private readonly List<string> _junctions = [];

    public void Dispose()
    {
        // Only the links themselves. A recursive delete fails on them.
        _junctions.ForEach(Directory.Delete);
        Directory.Delete(_root, recursive: true);
    }

    private void Write(string path, string text)
    {
        path = Path.Combine(Mod, path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static string Project(string id = "cccccccc-0000-4000-8000-000000000001", string dependencies = "") => $$"""
        {
          "$Bundles": { "VRage": "1.2.3.4" },
          "$Type": "VRage:Keen.VRage.Core.Project.VRageProjectData",
          "$Value": {
            "Name": "My Mod",
            "ProjectID": { "Guid": "{{id}}" },
            "ProjectDependencies": [{{dependencies}}]
          }
        }
        """;

    private static string Def(string type, string guid, string members = "", string bundles = """ "VRage": "1.2.3.4", "Game2": "1.2.3.4" """) => $$"""
        {
          "$Bundles": { {{bundles}} },
          "$Type": "Game2:{{type}}",
          "$Value": {
            "Guid": "{{guid}}"{{(members.Length > 0 ? "," : "")}}
            {{members}}
          }
        }
        """;

    private static string Meta(string guid) => $$"""
        { "$Bundles": { "VRage": "1.2.3.4" }, "$Type": "VRage:Keen.VRage.ContentPipeline.Metafiles.MetaData", "$Value": { "AssetID": "{{guid}}" } }
        """;

    private static string Partial(string basedOn, string changes, string type = "ItemDefinition", string kind = "Override") => $$"""
        {
          "$Bundles": { "VRage": "1.2.3.4", "Game2": "1.2.3.4" },
          "$Type": "VRage:Keen.VRage.ContentPipeline.Definitions.PartialDefinitionDiff",
          "$Value": {
            "BaseDefinition": "{{basedOn}}",
            "PartialDefinitionKind": "{{kind}}",
            "Manipulator": { {{changes}} },
            "DefinitionType": "Game2:Keen.Game2.Simulation.WorldObjects.Items.{{type}}"
          }
        }
        """;

    /// <summary>A made-up game with a few types, so the rules are tested without the real one.</summary>
    private GameContent FakeGame()
    {
        const string definition = "Keen.VRage.Library.Definitions.Definition", items = "Keen.Game2.Simulation.WorldObjects.Items.";
        var types = new TypeCatalog { Bundles = { ["VRage"] = "1.2.3.4", ["Game2"] = "1.2.3.4" } };
        types.Types[definition] = new() { Bundle = "VRage", Base = "System.Object", ObjectBuilder = definition + "ObjectBuilder" };
        types.Types[definition + "ObjectBuilder"] = new() { Bundle = "VRage", Base = "System.Object", Properties = new() { ["Guid"] = "System.Guid" } };
        types.Types[items + "ItemDefinition"] = new() { Bundle = "Game2", Base = definition, ObjectBuilder = ItemType };
        types.Types[ItemType] = new()
        {
            Bundle = "Game2",
            Base = definition + "ObjectBuilder",
            Properties = new()
            {
                ["DisplayName"] = "System.String", ["Mass"] = "System.Single", ["Stack"] = "System.Int32", ["Rare"] = "System.Boolean",
                ["Kind"] = items + "Kinds", ["Icon"] = "?", ["Next"] = items + "ItemDefinition",
                ["Parts"] = "System.Collections.Generic.List`1{" + items + "ItemDefinition}",
                ["Costs"] = "System.Collections.Generic.Dictionary`2{" + items + "ItemDefinition,System.Int32}",
                ["Limits"] = items + "Range`1{System.Int32}", ["Opaque"] = items + "Opaque",
            },
            OldProperties = ["Weight"],
        };
        types.Types[items + "Kinds"] = new() { Bundle = "Game2", Base = "System.Enum", EnumNames = ["Ore", "Tool"] };
        types.Types[items + "Range`1"] = new() { Bundle = "Game2", Base = "System.ValueType", Properties = new() { ["Min"] = "!0", ["Max"] = "!0" } };
        types.Types[items + "Opaque"] = new() { Bundle = "Game2", Base = "System.Object" };
        types.Types["Keen.Game2.Simulation.WorldObjects.CubeBlocks.CubeBlockDefinition"] = new() { Bundle = "Game2", Base = definition, ObjectBuilder = BlockType };
        types.Types[BlockType] = new() { Bundle = "Game2", Base = definition + "ObjectBuilder", Properties = new() { ["UIData"] = "?" } };
        types.OldNames[items + "OldItemDefinitionObjectBuilder"] = ItemType;
        return new GameContent(Path.Combine(_root, "Game"), "1.2.3.4", new GameContent.Index
        {
            Types = types,
            Definitions = { [new(GameItem)] = ItemType, [new(GameBlock)] = BlockType },
            Assets = { [new(GameItem)] = @"Items\GameItem.def", [new(GameTexture)] = @"Items\GameItem.png", [new(GameBlock)] = @"Blocks\GameBlock.def" },
        });
    }

    private IReadOnlyList<ModProblem> Check() => ModLint.Check(Mod, FakeGame(), wantsGame: true).Problems;

    private ModProblem Single(string code, ModSeverity severity, string file, int? line)
    {
        ModProblem p = Assert.Single(Check());
        Assert.Equal((code, severity, file, line), (p.Code, p.Severity, p.File, p.Line));
        return p;
    }

    private void Item(string members, string file = "Item.def", string guid = ItemA) => Write(@"Assets\" + file, Def(ItemType, guid, members));

    // ---- the project ----

    [Fact]
    public void CleanModHasNoProblems()
    {
        Item($$"""
            "DisplayName": "MyItem", "Mass": 1.5, "Stack": -3, "Rare": true, "Kind": "Ore, Tool", "Icon": "{G}{{Texture}}",
            "Next": "{{GameItem}}", "Parts": ["{{ItemB}}", "{{GameItem}}"], "Costs": [{ "$Key": "{{ItemB}}", "$Value": 5 }],
            "Limits": { "Min": 1, "Max": 2 }, "Opaque": { "Anything": [1] }
            """);
        Item($"\"Next\": \"{Guid.Empty}\", \"Icon\": \"{{G}}{GameTexture}\", \"Mass\": \"Infinity\", \"Parts\": null", "Other.def", ItemB);
        Write(@"Assets\Item.def.meta", Meta(ItemA));
        Write(@"Assets\Icon.png", "x");
        Write(@"Assets\Icon.png.meta", Meta(Texture));
        // The built copies have the same GUIDs. That is normal.
        Write(@"Content\Item.def", Def(ItemType, ItemA));
        Assert.Empty(Check());
    }

    [Fact]
    public void FolderWithoutProject()
    {
        File.Delete(Path.Combine(Mod, "MyMod.vrgproj"));
        Single("MOD001", ModSeverity.Error, ".", null);
        Assert.Throws<DirectoryNotFoundException>(() => ModLint.Check(Path.Combine(_root, "nowhere"), new ModLintOptions { UseGame = false }));
    }

    [Fact]
    public void SeveralProjects()
    {
        Write("Second.vrgproj", Project());
        Assert.Contains("MyMod.vrgproj, Second.vrgproj", Single("MOD002", ModSeverity.Error, "Second.vrgproj", null).Message);
    }

    [Theory]
    [InlineData("{ \"$Type\": ", 1)]
    [InlineData("{\n  \"$Type\": \"VRage:Something\",\n  \"$Value\": {}\n}", 1)]
    [InlineData("[]", 1)]
    [InlineData("\"text\"", 1)]
    public void UnreadableProject(string text, int line)
    {
        Write("MyMod.vrgproj", text);
        Single("MOD003", ModSeverity.Error, "MyMod.vrgproj", line);
    }

    [Fact]
    public void ProjectWithoutGuid()
    {
        Write("MyMod.vrgproj", Project(id: "x"));
        Single("MOD003", ModSeverity.Error, "MyMod.vrgproj", 6);
    }

    [Fact]
    public void ModThatIsNotBuilt()
    {
        Item("");
        File.Delete(Path.Combine(Mod, "Content", "definitionsets.vrb"));
        Assert.StartsWith("definitionsets.vrb missing", Single("MOD004", ModSeverity.Warning, "Content", null).Message);
    }

    [Fact]
    public void WithoutTheGameItSaysSo()
    {
        Item("\"Nonsense\": 1");
        ModProblem p = Assert.Single(ModLint.Check(Mod, game: null, wantsGame: true).Problems);
        Assert.Equal(("MOD005", ModSeverity.Warning), (p.Code, p.Severity));
        Assert.Empty(ModLint.Check(Mod, new ModLintOptions { UseGame = false }).Problems);
    }

    // ---- layout ----

    [Fact]
    public void InvalidJsonHasLineAndColumn()
    {
        Write(@"Assets\Item.def", "{\n  \"$Bundles\": {},\n  \"$Type\": oops\n}");
        Assert.Contains("line 3, column 12", Single("MOD010", ModSeverity.Error, @"Assets\Item.def", 3).Message);
    }

    [Theory]
    [InlineData("{ \"a\": 1, }")]
    [InlineData("{ } // comment")]
    [InlineData("")]
    [InlineData("\uFEFF{ }")]
    public void JsonIsAsStrictAsInTheGame(string text)
    {
        Write(@"Assets\Item.def", text);
        Single("MOD010", ModSeverity.Error, @"Assets\Item.def", 1);
    }

    [Theory]
    [InlineData("""{ "$Bundles": {}, "$Value": {} }""", "$Type missing")]
    [InlineData("""{ "$Type": "a", "$Bundles": {}, "$Value": {} }""", "in this order")]
    [InlineData("""{ "$Bundles": {}, "$Type": "a", "$Value": [] }""", "$Value an object")]
    [InlineData("[1]", "must be an object")]
    public void MissingParts(string text, string message)
    {
        Write(@"Assets\Item.def", text);
        Assert.Contains(message, Single("MOD011", ModSeverity.Error, @"Assets\Item.def", 1).Message);
    }

    [Theory]
    [InlineData("nonsense")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public void InvalidGuid(string guid)
    {
        Write(@"Assets\Item.def", Def("X", guid).Replace("Game2:X", "Game2:" + ItemType));
        Assert.Contains(Check(), p => p is { Code: "MOD012", Line: 5 });
    }

    [Fact]
    public void MissingGuidIsOnlyFineInBuiltContent()
    {
        string text = Def(ItemType, ItemA).Replace($"\"Guid\": \"{ItemA}\"", "");
        Write(@"Content\Item.def", text);
        Assert.Empty(Check());
        Write(@"Assets\Item.def", text);
        Single("MOD012", ModSeverity.Error, @"Assets\Item.def", 4);
    }

    [Fact]
    public void GuidDiffersFromMeta()
    {
        Item("");
        Write(@"Assets\Item.def.meta", Meta(ItemB));
        Single("MOD013", ModSeverity.Error, @"Assets\Item.def", 5);
    }

    // ---- types ----

    [Fact]
    public void UnknownType()
    {
        Write(@"Assets\Item.def", Def("Keen.Game2.Wrong.itemdefinitionobjectbuilder", ItemA));
        Assert.Contains($"Did you mean {ItemType}?", Single("MOD020", ModSeverity.Error, @"Assets\Item.def", 3).Message);
    }

    [Fact]
    public void DefinitionInsteadOfItsObjectBuilder()
    {
        Write(@"Assets\Item.def", Def(ItemType.Replace("ObjectBuilder", ""), ItemA));
        Assert.Contains("Use " + ItemType, Single("MOD020", ModSeverity.Error, @"Assets\Item.def", 3).Message);
    }

    [Fact]
    public void RenamedTypesAreStillKnown()
    {
        Write(@"Assets\Item.def", Def(ItemType.Replace("ItemDefinition", "OldItemDefinition"), ItemA));
        Assert.Empty(Check());
    }

    [Fact]
    public void TypesFromTheModsScripts()
    {
        Write(@"Scripts\Mine.cs", "namespace Mine; public class MyThingDefinition { }");
        Write(@"Assets\Item.def", Def("Mine.MyThingDefinitionObjectBuilder", ItemA));
        Assert.Empty(Check());
    }

    [Fact]
    public void BundleNotListed()
    {
        Write(@"Assets\Item.def", Def(ItemType, ItemA, bundles: "\"VRage\": \"1.2.3.4\""));
        Single("MOD021", ModSeverity.Error, @"Assets\Item.def", 3);
    }

    [Fact]
    public void NewerBundle()
    {
        Write(@"Assets\Item.def", Def(ItemType, ItemA, bundles: "\"Game2\": \"9.9.9.9\""));
        Single("MOD022", ModSeverity.Warning, @"Assets\Item.def", 2);
    }

    [Fact]
    public void UnknownProperty()
    {
        Item("\"mass\": 1");
        Assert.Contains("Did you mean Mass?", Single("MOD023", ModSeverity.Error, @"Assets\Item.def", 6).Message);
    }

    [Fact]
    public void RemovedPropertyIsFineInAnOlderFile()
    {
        Write(@"Assets\Item.def", Def(ItemType, ItemA, "\"Weight\": 1", "\"Game2\": \"1.0.0.0\""));
        Assert.Empty(Check());
    }

    [Theory]
    [InlineData("\"Mass\": \"heavy\"", "a number")]
    [InlineData("\"Stack\": 1.5", "a whole number")]
    [InlineData("\"Rare\": \"true\"", "true or false")]
    [InlineData("\"DisplayName\": 5", "a text")]
    [InlineData("\"Kind\": \"Food\"", "no value 'Food'")]
    [InlineData("\"Next\": \"GameItem\"", "the GUID of a definition")]
    [InlineData("\"Parts\": 1", "a list")]
    [InlineData("\"Limits\": { \"Min\": true }", "a whole number")]
    [InlineData("\"Icon\": \"{G}icon.png\"", "followed by a GUID")]
    public void WrongValue(string member, string message)
    {
        Item(member);
        Assert.Contains(message, Single("MOD024", ModSeverity.Error, @"Assets\Item.def", 6).Message);
    }

    // ---- GUIDs and references ----

    [Fact]
    public void DuplicateGuid()
    {
        Item("");
        Item("", "Second.def");
        Assert.Contains(@"Assets\Item.def", Single("MOD030", ModSeverity.Error, @"Assets\Second.def", 5).Message);
    }

    [Fact]
    public void GuidOfTheGame()
    {
        Item("", guid: GameItem);
        ModProblem p = Single("MOD031", ModSeverity.Error, @"Assets\Item.def", 5);
        Assert.Contains(@"Items\GameItem.def", p.Message);
        Assert.Contains("partial definition", p.Message);
    }

    [Theory]
    [InlineData("\"Next\": \"" + Nothing + "\"")]
    [InlineData("\"Parts\": [\"" + Nothing + "\"]")]
    [InlineData("\"Parts\": { \"$DeltaEncoded\": true, \"Removed\": [\"" + Nothing + "\"], \"Added\": [\"" + Nothing + "\"] }")]
    [InlineData("\"Costs\": [{ \"$Key\": \"" + Nothing + "\", \"$Value\": 1 }]")]
    [InlineData("\"Next\": \"" + GameTexture + "\"")]
    public void UnknownDefinition(string member)
    {
        Item(member);
        Single("MOD040", ModSeverity.Error, @"Assets\Item.def", 6);
    }

    [Fact]
    public void ReferencesToOtherModsAreOnlyWarnings()
    {
        Write("MyMod.vrgproj", Project(dependencies: $$"""{ "Guid": "{{Nothing}}" }"""));
        Item($"\"Next\": \"{Nothing}\"");
        Single("MOD040", ModSeverity.Warning, @"Assets\Item.def", 6);
    }

    [Fact]
    public void ReferenceToAnotherKindOfDefinition()
    {
        Item($"\"Next\": \"{GameBlock}\"");
        Assert.Contains("is a CubeBlockDefinition", Single("MOD041", ModSeverity.Error, @"Assets\Item.def", 6).Message);
    }

    [Fact]
    public void UnknownAsset()
    {
        Item($"\"Icon\": \"{{G}}{Nothing}\"");
        Single("MOD042", ModSeverity.Warning, @"Assets\Item.def", 6);
    }

    [Fact]
    public void PartialDefinitions()
    {
        Write(@"Assets\Good.partialdef", Partial(GameItem, "\"Mass\": 2"));
        Assert.Empty(Check());
        Write(@"Assets\Good.partialdef", Partial(Nothing, "\"Mass\": \"x\""));
        Assert.Equal(["MOD043", "MOD024"], Check().Select(p => p.Code));
        Write(@"Assets\Good.partialdef", Partial(GameItem, "", type: "Nonsense"));
        Assert.Equal(["MOD020"], Check().Select(p => p.Code));
    }

    [Fact]
    public void MissingFilesAndCase()
    {
        Write(@"Content\Texts\Readme.txt", "x");
        Item("\"Icon\": \"{FH}Texts/readme.txt\"");
        Single("MOD051", ModSeverity.Warning, @"Assets\Item.def", 6);
        Item("\"Icon\": \"{FH}Texts/gone.txt\"");
        Single("MOD050", ModSeverity.Error, @"Assets\Item.def", 6);
        Item("");
        Write(@"Assets\Gone.png.meta", Meta(Texture));
        Single("MOD050", ModSeverity.Warning, @"Assets\Gone.png.meta", null);
    }

    [Fact]
    public void ReadsTheListOfBuiltFiles()
    {
        byte[] Entry(string guid, string path) =>
            [.. Encoding.Unicode.GetBytes("{G}" + guid), 1, .. BitConverter.GetBytes(path.Length * 2), .. Encoding.Unicode.GetBytes(path)];
        // A GUID without a path, as the file has them in other places, then two entries.
        byte[] file = [7, .. Encoding.Unicode.GetBytes("{G}" + Nothing), 0, 0, 0, 0, 0, .. Entry(ItemA, @"Items\Item.def"), 9, 9, .. Entry(Texture, @"Items\Icon.png")];
        var assets = new Dictionary<Guid, string>();
        GameContent.ReadAssets(file, assets);
        Assert.Equal(new() { [new(ItemA)] = @"Items\Item.def", [new(Texture)] = @"Items\Icon.png" }, assets);
    }

    [Theory]
    [InlineData("../../secret.txt")]
    [InlineData("Texts/../Texts/Readme.txt")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData("//C:/Windows/win.ini")]
    [InlineData("..")]
    [InlineData("Texts/.. /Readme.txt")]
    public void PathsOutOfTheMod(string path)
    {
        Write(@"Content\Texts\Readme.txt", "x");
        File.WriteAllText(Path.Combine(_root, "secret.txt"), "x");
        Item("\"Icon\": \"{FH}" + path + "\"");
        Assert.Contains("leads out of the mod", Single("MOD050", ModSeverity.Error, @"Assets\Item.def", 6).Message);
    }

    // ---- files that can't be read ----

    // A real .NET DLL, cut off or with its tables overwritten, so that Cecil fails in different places.
    private void DamagedDll(string how)
    {
        byte[] dll = File.ReadAllBytes(typeof(ModLint).Assembly.Location);
        if (how == "text")
            dll = "not a DLL"u8.ToArray();
        else if (how == "cut")
            dll = dll[..(dll.Length / 2)];
        else if (how == "tables")
        {
            int metadata = dll.AsSpan().IndexOf("BSJB"u8);
            dll.AsSpan(metadata + 120, 4000).Fill(0xEE);
        }
        Directory.CreateDirectory(Path.Combine(Mod, "Scripts"));
        File.WriteAllBytes(Path.Combine(Mod, "Scripts", "Broken.dll"), dll);
    }

    [Theory]
    [InlineData("text")]
    [InlineData("cut")]
    [InlineData("tables")]
    public void DamagedDllIsReportedAndItsTypesAreNot(string how)
    {
        DamagedDll(how);
        Write(@"Assets\Item.def", Def("X", ItemA, bundles: "\"Broken\": \"1.0.0.0\"").Replace("Game2:X", "Broken:Mine.ThingObjectBuilder"));
        Assert.Contains("Types from it are not checked", Single("MOD006", ModSeverity.Warning, @"Scripts\Broken.dll", null).Message);
        // A bundle that was read is still checked.
        Write(@"Assets\Item.def", Def("Keen.Game2.Nonsense", ItemA));
        Assert.Equal(["MOD020", "MOD006"], Check().Select(p => p.Code));
    }

    [Fact]
    public void NativeDllIsNoProblem()
    {
        Directory.CreateDirectory(Path.Combine(Mod, "Scripts"));
        File.Copy(Path.Combine(Environment.SystemDirectory, "version.dll"), Path.Combine(Mod, "Scripts", "Native.dll"));
        Item("");
        Assert.Empty(Check());
    }

    [Fact]
    public void LockedFilesAreReported()
    {
        Write(@"Scripts\Mine.cs", "namespace Mine; public class MyThingDefinition { }");
        Write(@"Assets\Item.def", Def("Mine.MyThingDefinitionObjectBuilder", ItemA, $"\"Icon\": \"{{G}}{Texture}\""));
        using (File.Open(Path.Combine(Mod, "Scripts", "Mine.cs"), FileMode.Open, FileAccess.Read, FileShare.None))
        using (File.Open(Path.Combine(Mod, "Content", "contentcache.vrb"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Equal([("MOD006", @"Content\contentcache.vrb"), ("MOD006", @"Scripts\Mine.cs")], Check().Select(p => (p.Code, p.File)));
        Assert.Equal(["MOD042"], Check().Select(p => p.Code));
    }

    // ---- links ----

    private void Junction(string link, string target)
    {
        link = Path.Combine(Mod, link);
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { RedirectStandardOutput = true, CreateNoWindow = true })!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
        _junctions.Add(link);
    }

    [Fact]
    public void EachFolderIsReadOnceWhateverLinksToIt()
    {
        Item("", @"Real\Item.def");
        Write(@"Content\Item.def", Def(ItemType, ItemA));
        string outside = Path.Combine(_root, "Shared");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "Other.def"), Def(ItemType, ItemB));

        Junction(@"Assets\Again", Path.Combine(Mod, "Assets", "Real"));
        Junction(@"Assets\Loop", Path.Combine(Mod, "Assets"));
        Junction(@"Assets\Up", Mod);
        Junction(@"Assets\Real\Out", outside);
        Junction(@"Assets\Out2", outside);
        Directory.CreateDirectory(Path.Combine(_root, "Gone"));
        Junction(@"Assets\Dead", Path.Combine(_root, "Gone"));
        Directory.Delete(Path.Combine(_root, "Gone"));

        Assert.Empty(Check());
        ModFolder mod = ModFolder.Load(Mod);
        Assert.Equal(2, mod.Definitions.Count);
        Assert.Contains(mod.Definitions, d => d.File == @"Assets\Real\Item.def");
        Assert.Contains(mod.Definitions, d => d.Guid == new Guid(ItemB));
    }

    // ---- numbers ----

    [Theory]
    [InlineData("System.Byte", "255", "300")]
    [InlineData("System.Byte", "0", "-1")]
    [InlineData("System.SByte", "-128", "128")]
    [InlineData("System.Int16", "-32768", "32768")]
    [InlineData("System.UInt16", "65535", "70000")]
    [InlineData("System.Int32", "2147483647", "5000000000")]
    [InlineData("System.UInt32", "4294967295", "4294967296")]
    [InlineData("System.Int64", "-9223372036854775808", "9223372036854775808")]
    [InlineData("System.UInt64", "18446744073709551615", "18446744073709551616")]
    [InlineData("System.Int32", "1", "1.0")]
    [InlineData("System.Int32", "1000", "1e3")]
    public void WholeNumbersMustFitTheirType(string type, string good, string bad)
    {
        GameContent game = FakeGame();
        game.Types.Types[ItemType].Properties!["Stack"] = type;
        Item("\"Stack\": " + good);
        Assert.Empty(ModLint.Check(Mod, game, wantsGame: true).Problems);
        Item("\"Stack\": " + bad);
        ModProblem p = Assert.Single(ModLint.Check(Mod, game, wantsGame: true).Problems);
        Assert.Equal(("MOD024", ModSeverity.Error), (p.Code, p.Severity));
        Assert.Contains("a whole number from", p.Message);
    }

    // ---- the mod's definitions ----

    [Fact]
    public void ListsDefinitions()
    {
        Item("\"DisplayName\": \"MyItemKey\"");
        Write(@"Assets\Block.def", Def(BlockType, BlockA, "\"UIData\": { \"Name\": \"No text\" }"));
        Write(@"Assets\Change.partialdef", Partial(GameItem, "\"Mass\": 2"));
        Write(@"Assets\Texts\de-DE\My.loc-texts", """{ "MyItemKey": "Mein Ding" }""");
        Write(@"Assets\Texts\en-US\My.loc-texts", """{ "MyItemKey": "My Item" }""");

        ModFolder mod = ModFolder.Load(Mod);
        Assert.Equal(("My Mod", new Guid("cccccccc-0000-4000-8000-000000000001")), (mod.Name, mod.ProjectId!.Value));
        var byFile = mod.Definitions.ToDictionary(d => Path.GetFileName(d.File));
        Assert.Equal(3, byFile.Count);
        ModDefinition item = byFile["Item.def"], block = byFile["Block.def"], change = byFile["Change.partialdef"];
        Assert.Equal((new Guid(ItemA), ItemType, ModDefinitionKind.Item, "My Item", false), (item.Guid, item.Type, item.Kind, item.DisplayName, item.IsOverride));
        Assert.Equal((new Guid(BlockA), ModDefinitionKind.Block, "No text"), (block.Guid, block.Kind, block.DisplayName));
        Assert.Equal((new Guid(GameItem), ModDefinitionKind.Item, true), (change.BaseGuid!.Value, change.Kind, change.IsOverride));
    }

    // ---- SDK and command line ----

    [Fact]
    public void SdkAssertion()
    {
        var offline = new ModLintOptions { UseGame = false };
        Item("");
        Assert.Single(ModAssert.NoErrors(Mod, offline).Mod.Definitions);
        Item("", "Second.def");
        Assert.Contains("MOD030", Assert.ThrowsAny<XunitException>(() => ModAssert.NoErrors(Mod, offline)).Message);
    }

    [Theory]
    [InlineData("mod")]
    [InlineData("mod", "lint")]
    [InlineData("mod", "lint", @"C:\no\such\folder")]
    [InlineData("mod", "lint", ".", "--game", @"C:\no\such\game")]
    public async Task UsageErrors(params string[] argv) => Assert.Equal(2, await Cli.Program.Main(argv));

    // ---- against the installed game ----

    [GameFact]
    public void RealGameKnowsItsTypes()
    {
        GameContent game = GameContent.Load(GameFactAttribute.Game!);
        string someItem = game.Definitions.First(d => d.Value == ItemType).Key.ToString(), someBlock = game.Definitions.First(d => d.Value == BlockType).Key.ToString();
        Item("\"ShouldAutoEquip\": true, \"ExplosiveRisk\": 0.5");
        Write(@"Assets\Change.partialdef", Partial(someItem, "\"IsRareLoot\": true"));
        Assert.Empty(ModLint.Check(Mod, game, wantsGame: true).Problems);

        Item("\"ShouldAutoEquip\": 1, \"Nonsense\": 2");
        Write(@"Assets\Change.partialdef", Partial(someBlock, ""));
        Item("", "Copy.def", someItem);
        Assert.Equal(["MOD041", "MOD031", "MOD023", "MOD024"], ModLint.Check(Mod, game, wantsGame: true).Problems.Select(p => p.Code));
    }

    [GameFact]
    public void EveryDllOfTheGameCanBeRead()
    {
        string cache = Path.Combine(_root, "cache");
        Assert.Empty(GameContent.Open(GameFactAttribute.Game!, cache).Types.Unreadable);
        Assert.Single(Directory.GetFiles(cache));
    }

    [GameFact]
    public void TheGamesOwnContentHasNoErrors()
    {
        foreach (string project in new[] { @"GameData\Vanilla", @"VRage\GameData\Engine" })
        {
            ModLintResult r = ModLint.Check(Path.Combine(GameFactAttribute.Game!, project));
            Assert.True(r.Mod.Definitions.Count > 100);
            Assert.Empty(r.Errors);
        }
    }

    [GameFact]
    public async Task CommandLine()
    {
        Item("");
        Assert.Equal(0, await Cli.Program.Main(["mod", "lint", Mod]));
        Item("", "Second.def");
        Assert.Equal(1, await Cli.Program.Main(["mod", "lint", Mod, "--game", GameFactAttribute.Game!]));
    }

    [Fact]
    public void JsonOutput()
    {
        Item("");
        Item("", "Second.def");
        object output = Cli.Program.ModLintJson(ModLint.Check(Mod, new ModLintOptions { UseGame = false }));
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(output, output.GetType(), Protocol.Json.Indented));
        Assert.Equal(1, json.RootElement.GetProperty("errors").GetInt32());
        JsonElement problem = json.RootElement.GetProperty("problems")[0];
        Assert.Equal(("error", "MOD030", 5), (problem.GetProperty("severity").GetString(), problem.GetProperty("code").GetString(), problem.GetProperty("line").GetInt32()));
    }
}
