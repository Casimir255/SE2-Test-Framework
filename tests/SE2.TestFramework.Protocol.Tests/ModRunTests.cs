using System.Text.Json;
using SE2.TestFramework.Agent;
using SE2.TestFramework.Cli;
using SE2.TestFramework.Client;
using SE2.TestFramework.Mcp;
using SE2.TestFramework.Mcp.Tools;
using SE2.TestFramework.Mods;
using SE2.TestFramework.Sdk;
using Xunit;
using Xunit.Sdk;

namespace SE2.TestFramework.Protocol.Tests;

/// <summary>Small mods in a temp folder.</summary>
internal static class TestMod
{
    public const string Id = "cccccccc-0000-4000-8000-000000000001";
    public const string Block = "aaaaaaaa-0000-4000-8000-000000000001";
    public const string Item = "aaaaaaaa-0000-4000-8000-000000000002";
    public const string Other = "aaaaaaaa-0000-4000-8000-000000000003";

    public static string Create(string parent, string name, string id = Id, string? file = null, string version = "\"1.0.0.0\"", string type = "Mod", bool built = true)
    {
        string folder = Path.Combine(parent, name);
        Write(folder, (file ?? name) + ".vrgproj", $$"""
            { "$Bundles": { "VRage": "1.2.3.4" }, "$Type": "VRage:Keen.VRage.Core.Project.VRageProjectData",
              "$Value": { "Name": "{{name}}", "Version": {{version}}, "Type": "{{type}}", "ProjectID": { "Guid": "{{id}}" } } }
            """);
        Definition(folder, "Blocks", "TestBlock", "Keen.Game2.Simulation.WorldObjects.CubeBlocks.CubeBlockDefinitionObjectBuilder", Block);
        Definition(folder, "Items", "TestItem", "Keen.Game2.Simulation.WorldObjects.Items.ItemDefinitionObjectBuilder", Item);
        Definition(folder, "Other", "TestOther", "Keen.Game2.Simulation.Made.UpDefinitionObjectBuilder", Other);
        if (built)
            foreach (string f in new[] { "definitionsets.vrb", "contentcache.vrb" })
                Write(folder, Path.Combine("Content", f), "");
        return folder;
    }

    private static void Definition(string folder, string dir, string name, string type, string guid)
    {
        Write(folder, Path.Combine("Assets", dir, name + ".def"),
            $$"""{ "$Bundles": { "Game2": "1.2.3.4" }, "$Type": "Game2:{{type}}", "$Value": { "Guid": "{{guid}}" } }""");
        Write(folder, Path.Combine("Assets", dir, name + ".def.meta"),
            $$"""{ "$Bundles": { "VRage": "1.2.3.4" }, "$Type": "VRage:Keen.VRage.ContentPipeline.Metafiles.MetaData", "$Value": { "AssetID": "{{guid}}" } }""");
    }

    public static void Write(string folder, string path, string text)
    {
        path = Path.Combine(folder, path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}

/// <summary>What launch --mod checks before the game starts. Never looks at the real list of local mods.</summary>
public sealed class ModLaunchTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("se2t-mods-").FullName;
    private string Dir(string name) => Path.Combine(_root, name);
    private string Index => Dir("ModIndex");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private ModLaunch Prepare(params string[] folders) => ModLaunch.Prepare(folders, skipLint: false, gameFolder: null, Index);
    private string Refused(params string[] folders) => Assert.Throws<ModException>(() => Prepare(folders)).Message;

    [Fact]
    public void Folders_and_ids_for_the_game()
    {
        string a = TestMod.Create(Dir("one"), "ModA"), b = TestMod.Create(Dir("one"), "ModB", id: TestMod.Other);
        ModLaunch launch = Prepare(a, b + Path.DirectorySeparatorChar, a);

        Assert.Equal([Dir("one")], launch.SearchDirs);
        Assert.Equal([$"local:{TestMod.Id}", $"local:{TestMod.Other}"], launch.Mods);
        LaunchOptions options = launch.Options(new LaunchOptions { Scenario = "EmptyWorld", NoBuild = true });
        Assert.Null(options.Scenario);
        List<string> args = GameLauncher.BuildArguments("run.ps1", options);
        Assert.Equal(Dir("one"), args[args.IndexOf("-ModDirs") + 1]);
        Assert.DoesNotContain("-Scenario", args);
    }

    [Fact]
    public void Nothing_is_written()
    {
        string mod = TestMod.Create(Dir("one"), "ModA");
        File.WriteAllText(Index, "{}");
        string[] before = Snapshot();
        Prepare(mod);
        Assert.Equal(before, Snapshot());

        string[] Snapshot() => [.. Directory.EnumerateFileSystemEntries(_root, "*", SearchOption.AllDirectories).Order().Select(f => $"{f} {File.GetLastWriteTimeUtc(f):O}")];
    }

    [Fact]
    public void Mods_the_game_would_not_find_or_load_are_refused()
    {
        Assert.Contains("No such mod folder", Refused(Dir("none")));
        Directory.CreateDirectory(Dir("empty"));
        Assert.Contains("is not a mod", Refused(Dir("empty")));
        Assert.Contains("rename", Refused(TestMod.Create(Dir("a"), "Folder", file: "Project")));
        Assert.Contains("no Version", Refused(TestMod.Create(Dir("b"), "Mod", version: "null")));
        Assert.Contains("must be Mod", Refused(TestMod.Create(Dir("c"), "Mod", type: "Vanilla")));
        Assert.Contains("';'", Refused(TestMod.Create(Dir("d;e"), "Mod")));
    }

    [Fact]
    public void Lint_errors_and_a_mod_that_is_not_built_stop_the_launch_unless_skipped()
    {
        string unbuilt = TestMod.Create(Dir("a"), "Mod", built: false), broken = TestMod.Create(Dir("b"), "Mod");
        TestMod.Write(broken, @"Assets\Bad.def", "{ nope");

        Assert.Contains("isn't built", Refused(unbuilt));
        Assert.Contains(ModCodes.BadJson, Refused(broken));
        foreach (string mod in new[] { unbuilt, broken })
            Assert.Single(ModLaunch.Prepare([mod], skipLint: true, gameFolder: null, Index).Mods);
    }

    [Fact]
    public void A_change_after_the_build_is_a_warning()
    {
        string mod = TestMod.Create(Dir("a"), "Mod");
        foreach (string file in Directory.EnumerateFiles(Path.Combine(mod, "Assets"), "*", SearchOption.AllDirectories))
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddHours(-1));
        Assert.Empty(Prepare(mod).Warnings);
        File.SetLastWriteTimeUtc(Path.Combine(mod, "Assets", "Items", "TestItem.def"), DateTime.UtcNow.AddHours(1));
        Assert.Contains("changed since", Assert.Single(Prepare(mod).Warnings));
    }

    [Theory]
    [InlineData("""{ "$Value": { "Projects": { "ID": "PATH" } } }""")]
    [InlineData("""{ "$Bundles": {}, "$Value": { "Projects": [ { "Key": "ID", "Value": "PATH" } ], "Later": 5 } }""")]
    public void The_same_mod_in_the_hubs_list_is_fine_but_a_copy_elsewhere_is_not(string index)
    {
        string mod = TestMod.Create(Dir("one"), "ModA"), copy = TestMod.Create(Dir("two"), "ModA");
        void List(string folder)
        {
            string text = index.Replace("ID", TestMod.Id).Replace("PATH", Path.Combine(folder, "ModA.vrgproj").Replace(@"\", @"\\"));
            File.WriteAllText(Index, text);
        }

        Prepare(mod); // no list, and the copy is in no folder the game looks at
        List(mod);
        Prepare(mod);
        List(copy);
        string message = Refused(mod);
        Assert.Contains(copy, message);
        Assert.Contains("same project id", message);
        File.WriteAllText(Index, "not json");
        Prepare(mod);
    }

    [Fact]
    public void Two_mods_with_one_id_are_refused_also_next_to_each_other()
    {
        string a = TestMod.Create(Dir("one"), "ModA");
        TestMod.Create(Dir("one"), "ModB");
        Assert.Contains("ModB", Refused(a));
        string game = Dir("game");
        string b = TestMod.Create(Dir("two"), "ModC");
        TestMod.Create(Path.Combine(game, "GameData"), "Installed");
        Assert.Contains("Installed", Assert.Throws<ModException>(() => ModLaunch.Prepare([b], skipLint: true, game, Index)).Message);
    }

    [Fact]
    public void The_game_cannot_start_into_a_world_with_mods()
    {
        foreach (var o in new[] { new LaunchOptions { World = "W" }, new LaunchOptions { Scenario = "S" } })
            Assert.Throws<ArgumentException>(() => GameLauncher.BuildArguments("run.ps1", o with { ModSearchDirs = [@"C:\Mods"] }));
        foreach (string dir in new[] { @"C:\Mods\", @"C:\a;b", "Mods" })
            Assert.Throws<ArgumentException>(() => GameLauncher.BuildArguments("run.ps1", new LaunchOptions { ModSearchDirs = { dir } }));
    }

    [Fact]
    public void The_agent_reads_the_folders_back()
    {
        Assert.Equal([@"C:\My Mods", @"D:\b"], ModDirs.FromCommandLine(["game.exe", "-plugins:a.dll", @"-globalProjectDirs:C:\My Mods;""D:\b\"";relative;;c:\my mods"]));
        Assert.Empty(ModDirs.FromCommandLine(["game.exe", "-plugins:a.dll"]));
    }

    [Fact]
    public async Task The_world_is_loaded_with_the_mods()
    {
        using var agent = new FakeAgent();
        agent.Respond = r => r.Method switch
        {
            Methods.WorldState => JsonRpcResponse.Ok(r.Id, new WorldStateResult { State = "loaded", LoadedByAgent = true }),
            Methods.PlayerGet => JsonRpcResponse.Ok(r.Id, new PlayerInfo { Character = new EntityInfo { Id = "1:1" } }),
            _ => null,
        };
        using var client = new Se2Client(agent.Endpoint);
        ModLaunch launch = Prepare(TestMod.Create(Dir("one"), "ModA"));
        await launch.LoadWorldAsync(client, null, null, DateTime.UtcNow.AddSeconds(5));
        await launch.LoadWorldAsync(client, null, "My Save", DateTime.UtcNow.AddSeconds(5));

        var calls = agent.Seen.Where(s => s.Method is Methods.WorldCreate or Methods.WorldLoad).ToList();
        Assert.Contains("\"scenario\":\"EmptyWorld\"", calls[0].Params);
        Assert.Contains("\"save\":\"My Save\"", calls[1].Params);
        Assert.All(calls, c => Assert.Contains($"\"mods\":[\"local:{TestMod.Id}\"]", c.Params));
    }

    [Fact]
    public async Task The_deadline_counts_for_the_load_too()
    {
        using var agent = new FakeAgent();
        agent.Respond = r =>
        {
            if (r.Method == Methods.WorldCreate)
                Thread.Sleep(3000);
            return null;
        };
        using var client = new Se2Client(agent.Endpoint);
        ModLaunch launch = Prepare(TestMod.Create(Dir("one"), "ModA"));
        Assert.Contains("in time", (await Assert.ThrowsAsync<TimeoutException>(() => launch.LoadWorldAsync(client, null, null, DateTime.UtcNow.AddMilliseconds(1500)))).Message);
        Assert.Contains("no world is loaded", (await Assert.ThrowsAsync<TimeoutException>(() => launch.LoadWorldAsync(client, null, null, DateTime.UtcNow.AddSeconds(-1)))).Message);
        Assert.Single(agent.Seen);
    }

    /// <summary>The mod in samples, against the installed game. It may not be built here.</summary>
    [GameFact]
    public void The_sample_mod_is_fine()
    {
        DirectoryInfo? repo = new(AppContext.BaseDirectory);
        while (!Directory.Exists(Path.Combine(repo!.FullName, "samples", "SampleMod")))
            repo = repo.Parent;
        string mod = Path.Combine(repo.FullName, "samples", "SampleMod");
        ModLintResult lint = ModAssert.NoErrors(mod);
        Assert.All(lint.Warnings, w => Assert.Equal(ModCodes.NotBuilt, w.Code));
        Assert.Single(lint.Mod.Definitions, d => d.Kind == ModDefinitionKind.Block);
        Assert.Single(lint.Mod.Definitions, d => d.Kind == ModDefinitionKind.Item);
        Assert.Equal([Path.GetDirectoryName(mod)!], ModLaunch.Prepare([mod], skipLint: true, GameFactAttribute.Game, Index).SearchDirs);
    }

    [Fact]
    public void Arguments()
    {
        var args = CommandLine.Parse("launch", "--mod", @"C:\My Mods\A", "--mod", "b", "--skip-lint", "--scenario", "S");
        Assert.Equal([@"C:\My Mods\A", "b"], args.GetValue(SessionArgs.Mod)!);
        Assert.True(args.GetValue(SessionArgs.SkipLint));
        Assert.Equal(["C:\\My Mods\\A"], CommandLine.Parse("mod", "check", @"C:\My Mods\A").Words());
        var create = EntityArgs.NewGrid(CommandLine.Parse("spawn", "--block", "Lamp", "--at", "1,2,3", "--name", "G", "--static"));
        Assert.Equal(new GridCreateParams { Block = "Lamp", Position = new Vec3(1, 2, 3), Name = "G", Static = true }, create);
        Assert.Null(EntityArgs.NewGrid(CommandLine.Parse("spawn", "Ship", "--at", "1,2,3")));
        foreach (string line in new[] { "spawn Ship --block Lamp --at 1,2,3", "spawn --block Lamp", "spawn Ship --static --at 1,2,3" })
            Assert.Throws<FormatException>(() => EntityArgs.NewGrid(CommandLine.Parse(line.Split(' '))));
    }
}

/// <summary>The check of a mod against a stand-in game.</summary>
public sealed class ModCheckTests : IDisposable
{
    private static readonly ModCheckOptions Quick = new() { BlockTimeout = TimeSpan.FromMilliseconds(300), LogDelay = TimeSpan.Zero };

    private readonly string _root = Directory.CreateTempSubdirectory("se2t-check-").FullName;
    private readonly string _mod;
    private readonly FakeAgent _agent = new();
    private readonly Se2Client _client;

    // The stand-in game's state.
    private WorldStateResult _world = new() { State = "loaded", LoadedByAgent = true, WorldId = "w1" };
    private List<ModInfo> _active = [new() { Id = TestMod.Id, Name = "MyMod" }];
    private bool _paused;
    private readonly Dictionary<string, CheckedDefinition> _known = new()
    {
        [TestMod.Block] = new() { Id = TestMod.Block, Loaded = true, Kind = "block", Name = "TestBlock", Type = "T.Block", Placeable = true, FromMod = true },
        [TestMod.Item] = new() { Id = TestMod.Item, Loaded = true, Kind = "item", Name = "TestItem", Type = "T.Item", FromMod = true },
        [TestMod.Other] = new() { Id = TestMod.Other, Loaded = true, Kind = "other", Name = "TestOther", Type = "T.Other", FromMod = true },
    };
    private BlockInfo? _block = new() { Id = "8:1", Functional = true, BuildProgress = 1 };
    private readonly List<ErrorEntry> _errors = [];
    private readonly HashSet<string> _grids = [];
    private Func<JsonRpcRequest, JsonRpcResponse?>? _special;

    public ModCheckTests()
    {
        _mod = TestMod.Create(_root, "MyMod");
        _client = new Se2Client(_agent.Endpoint);
        _agent.Respond = r => _special?.Invoke(r) ?? Answer(r);
    }

    public void Dispose()
    {
        _client.Dispose();
        _agent.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private JsonRpcResponse? Answer(JsonRpcRequest r)
    {
        JsonRpcResponse Ok(object result) => JsonRpcResponse.Ok(r.Id, result);
        if (r.World != null && (r.World != _world.WorldId || !_world.LoadedByAgent))
            return JsonRpcResponse.Fail(r.Id, ErrorCodes.WorldChanged, "another world");
        if (r.World == null && r.Method != Methods.WorldState)
            return JsonRpcResponse.Fail(r.Id, ErrorCodes.InternalError, $"{r.Method} came without the world's id");
        switch (r.Method)
        {
            case Methods.WorldState: return Ok(_world);
            case Methods.ModsList: return Ok(new ModsListResult { Active = _active, Available = [new() { Id = TestMod.Id, Path = _mod }] });
            case Methods.SimState: return Ok(new SimState { Paused = _paused });
            case Methods.ModsCheck:
                var asked = r.ParamsAs<ModsCheckParams>();
                return Ok(new ModsCheckResult
                {
                    Definitions = [.. asked.Definitions.Select(d => _known.GetValueOrDefault(d.Id) ?? new CheckedDefinition { Id = d.Id })],
                    Errors = ModMentions.Of(_errors, asked),
                });
            case Methods.LogMark: return Ok(new LogMark { Mark = _errors.Count });
            case Methods.ErrorsSince: return Ok(new ErrorsSinceResult { Errors = [.. _errors.Skip((int)r.ParamsAs<ErrorsSinceParams>().Since)] });
            case Methods.PlayerGet: return Ok(new PlayerInfo { Character = new EntityInfo { Id = "1:1", Position = new Vec3(10, 20, 30) } });
            case Methods.EnvGravity: return Ok(new EnvGravityResult { Gravity = new Vec3(0, 0, -5) });
            case Methods.GridsCreate:
                lock (_grids) _grids.Add("7:1");
                return Ok(new SpawnResult { Grids = [new EntityInfo { Id = "7:1" }] });
            case Methods.BlocksList: return Ok(new BlocksListResult { Blocks = _block == null ? [] : [_block] });
            case Methods.BlocksRemove: return Ok(new BlockRemoveResult { Grid = new GridAftermath { Gone = true } });
            case Methods.EntitiesDelete:
                lock (_grids) _grids.Clear();
                return JsonRpcResponse.Fail(r.Id, ErrorCodes.NotFound, "gone");
            case Methods.InventoryAdd or Methods.InventoryRemove: return Ok(new InventoryChange { Amount = 1 });
            default: return null;
        }
    }

    private Task<ModCheckResult> Run(CancellationToken ct = default) => ModCheck.RunAsync(_client, _mod, Quick, ct);

    private async Task<ModCheckEntry> Entry(string guid) => (await Run()).Definitions.Single(d => d.Guid == Guid.Parse(guid));

    private void Logs(string method, string message) => _special = r =>
    {
        if (r.Method == method)
            _errors.Add(new ErrorEntry { Seq = _errors.Count + 1, Message = message });
        return null;
    };

    [Fact]
    public async Task A_good_mod_passes_and_leaves_nothing_behind()
    {
        ModCheckResult r = await Run().AssertPassed();
        Assert.Equal((3, 0, 0), (r.Definitions.Count, r.Failed, r.Skipped));
        Assert.Empty(_grids);

        var create = JsonSerializer.Deserialize<GridCreateParams>(Assert.Single(_agent.Seen, s => s.Method == Methods.GridsCreate).Params, Json.Options)!;
        Assert.True(create.Static);
        Assert.Equal(TestMod.Block, create.Block);
        Assert.Equal(new Vec3(10, 20, 1030), create.Position with { X = 10 }); // against gravity
        Assert.Contains(_agent.Seen, s => s.Method == Methods.BlocksRemove && s.Params.Contains("8:1"));
        Assert.Contains(_agent.Seen, s => s.Method == Methods.InventoryRemove && s.Params.Contains("\"amount\":1"));
    }

    [Fact]
    public async Task What_is_not_loaded_or_something_else_fails()
    {
        _known.Remove(TestMod.Other);
        _known[TestMod.Item] = _known[TestMod.Item] with { Kind = "other", Type = "T.Strange" };
        ModCheckResult r = await Run();
        Assert.False(r.Passed);
        Assert.Equal(2, r.Failed);
        Assert.Contains("not loaded", r.Definitions.Single(d => d.Guid == Guid.Parse(TestMod.Other)).Reason);
        Assert.Contains("T.Strange", r.Definitions.Single(d => d.Guid == Guid.Parse(TestMod.Item)).Reason);
        Assert.Contains("not loaded", Assert.ThrowsAny<XunitException>(() => r.AssertPassed()).Message);
    }

    [Fact]
    public async Task The_clients_half_of_a_block_is_skipped()
    {
        _known[TestMod.Block] = _known[TestMod.Block] with { Placeable = false, Note = "only the client's half of a block uses it" };
        ModCheckResult r = await Run().AssertPassed();
        Assert.Equal(1, r.Skipped);
        Assert.DoesNotContain(_agent.Seen, s => s.Method == Methods.GridsCreate);
    }

    [Fact]
    public async Task A_block_that_does_not_work_fails_and_its_grid_is_deleted()
    {
        _block = _block! with { Functional = false };
        Assert.Contains("not functional", (await Entry(TestMod.Block)).Reason);
        _block = null;
        Assert.Contains("took the block away", (await Entry(TestMod.Block)).Reason);
        _special = r => r.Method == Methods.GridsCreate ? JsonRpcResponse.Fail(r.Id, ErrorCodes.InternalError, "spawner threw") : null;
        Assert.Contains("spawner threw", (await Entry(TestMod.Block)).Reason);
        Assert.Equal(3, _agent.Seen.Count(s => s.Method == Methods.EntitiesDelete));
        Assert.Contains("name:mod check", _agent.Seen.Last(s => s.Method == Methods.EntitiesDelete).Params);
    }

    [Fact]
    public async Task A_cancelled_run_deletes_its_grid_too()
    {
        using var cancel = new CancellationTokenSource();
        _special = r =>
        {
            if (r.Method == Methods.BlocksList)
                cancel.Cancel();
            return null;
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(cancel.Token));
        Assert.Contains(_agent.Seen, s => s.Method == Methods.EntitiesDelete);
        Assert.Empty(_grids);
    }

    [Fact]
    public async Task Errors_belong_to_the_step_that_caused_them()
    {
        Logs(Methods.InventoryAdd, $"Exception occurred: boom in {TestMod.Id}\n   at A.B()");
        ModCheckResult r = await Run();
        ModCheckEntry failed = Assert.Single(r.Definitions, d => d.Status == ModCheckStatus.Failed);
        Assert.Equal((Guid.Parse(TestMod.Item), $"the game logged: Exception occurred: boom in {TestMod.Id}"), (failed.Guid, failed.Reason));
        Assert.Empty(r.Problems);
        Assert.Empty(r.Warnings);
    }

    [Fact]
    public async Task Errors_that_do_not_name_the_mod_are_warnings_of_the_run()
    {
        // Another plugin fails every tick, and something new comes once.
        _errors.Add(new ErrorEntry { Seq = 1, Message = "Other plugin threw" });
        _special = r =>
        {
            if (r.Method != Methods.WorldState)
                _errors.Add(new ErrorEntry { Seq = _errors.Count + 1, Message = "Other plugin threw" });
            if (r.Method == Methods.InventoryAdd)
                _errors.Add(new ErrorEntry { Seq = _errors.Count + 1, Message = "Exception occurred: boom" });
            return null;
        };
        ModCheckResult r = await Run().AssertPassed();
        Assert.Equal(2, r.Warnings.Count);
        Assert.Contains("boom", r.Warnings[0]);
        Assert.Matches(@"before the check: Other plugin threw \(\d+ times\)", r.Warnings[1]);
        Assert.Contains("warning", r.ToString());
        Assert.Contains("boom", JsonSerializer.Serialize(r.ToJson()));
    }

    [Fact]
    public async Task Many_errors_make_a_short_reason()
    {
        _special = r =>
        {
            if (r.Method == Methods.InventoryAdd)
                for (int i = 0; i < 500; i++)
                    _errors.Add(new ErrorEntry { Seq = _errors.Count + 1, Message = $"{TestMod.Item} {(i < 300 ? "same" : i)} {new string('x', 3000)}" });
            return null;
        };
        string reason = (await Entry(TestMod.Item)).Reason!;
        Assert.InRange(reason.Length, 100, 2600);
        Assert.Contains("(300 times)", reason);
        Assert.Contains("and 196 more", reason);
    }

    [Fact]
    public async Task A_change_of_the_games_definition_passes_only_when_the_game_says_it_was_applied()
    {
        const string changed = "bbbbbbbb-0000-4000-8000-000000000009", own = "aaaaaaaa-0000-4000-8000-000000000009";
        TestMod.Write(_mod, @"Assets\Other\Change.partialdef", $$"""
            { "$Bundles": { "VRage": "1.2.3.4" }, "$Type": "VRage:Keen.VRage.Library.Definitions.PartialDefinition",
              "$Value": { "DefinitionType": "Game2:Keen.Game2.Simulation.Made.UpDefinition", "PartialDefinitionKind": "Override", "BaseDefinition": "{{changed}}" } }
            """);
        TestMod.Write(_mod, @"Assets\Other\Change.partialdef.meta",
            $$"""{ "$Bundles": { "VRage": "1.2.3.4" }, "$Type": "VRage:Keen.VRage.ContentPipeline.Metafiles.MetaData", "$Value": { "AssetID": "{{own}}" } }""");
        TestMod.Write(_mod, @"Content\definitionsets.vrb", "new");
        async Task<ModCheckEntry> With(bool? applied)
        {
            _known[changed] = new() { Id = changed, Loaded = true, Kind = "other", Name = "Vanilla", Type = "T.Other", FromMod = applied };
            return await Entry(own);
        }

        ModCheckEntry unknown = await With(null);
        Assert.Equal(ModCheckStatus.Skipped, unknown.Status);
        Assert.Contains("can't tell whether the change was applied", unknown.Reason);
        ModCheckEntry not = await With(false);
        Assert.Equal(ModCheckStatus.Failed, not.Status);
        Assert.Contains("without this change", not.Reason);
        Assert.Equal(ModCheckStatus.Passed, (await With(true)).Status);
        string asked = _agent.Seen.Last(s => s.Method == Methods.ModsCheck).Params;
        Assert.Contains($"\"override\":\"{own}\"", asked);
        Assert.Contains($"\"project\":\"{TestMod.Id}\"", asked);
    }

    [Fact]
    public async Task A_guid_the_game_has_from_elsewhere_is_not_the_mods()
    {
        _known[TestMod.Other] = _known[TestMod.Other] with { FromMod = false };
        Assert.Contains("another project", (await Entry(TestMod.Other)).Reason);
        _known[TestMod.Other] = _known[TestMod.Other] with { FromMod = null };
        Assert.Equal(ModCheckStatus.Skipped, (await Entry(TestMod.Other)).Status);
    }

    [Fact]
    public async Task An_old_build_is_a_problem()
    {
        string item = Path.Combine(_mod, "Assets", "Items", "TestItem.def"), built = Path.Combine(_mod, "Content", "definitionsets.vrb");
        await Run().AssertPassed();
        File.SetLastWriteTimeUtc(item, DateTime.UtcNow.AddHours(1));
        Assert.Contains("changed since", Assert.Single((await Run()).Problems));
        File.SetLastWriteTimeUtc(built, DateTime.UtcNow.AddHours(2));
        ModCheckResult r = await Run();
        Assert.Contains("built after the game started", Assert.Single(r.Problems));
        Assert.False(r.Passed);
    }

    [Fact]
    public async Task Nothing_more_is_changed_once_the_player_opened_a_world()
    {
        _special = r =>
        {
            if (r.Method == Methods.BlocksList)
                _world = new() { State = "loaded", WorldId = "w2" };
            return null;
        };
        ModCheckResult r = await Run();
        Assert.False(r.Passed);
        Assert.Contains("world was closed", r.Definitions.Single(d => d.Guid == Guid.Parse(TestMod.Block)).Reason);
        Assert.Contains("not checked", r.Definitions.Single(d => d.Guid == Guid.Parse(TestMod.Item)).Reason);
        Assert.DoesNotContain(_agent.Seen, s => s.Method is Methods.InventoryAdd);
        Assert.NotEmpty(_grids); // the delete was refused
        _world = new() { State = "loaded", LoadedByAgent = true };
        Assert.Contains("older", (await Assert.ThrowsAsync<ModException>(() => Run())).Message);
    }

    [Fact]
    public async Task Errors_from_loading_go_to_the_definition_or_the_mod()
    {
        _errors.Add(new ErrorEntry { Seq = 1, Message = $"Can't resolve {TestMod.Other.ToUpperInvariant()}" });
        _errors.Add(new ErrorEntry { Seq = 2, Message = "Can't locate definitionsets.vrb for project MyMod" });
        _errors.Add(new ErrorEntry { Seq = 3, Message = "MyModern thing is broken" });
        ModCheckResult r = await Run();
        Assert.Equal(Guid.Parse(TestMod.Other), Assert.Single(r.Definitions, d => d.Status == ModCheckStatus.Failed).Guid);
        Assert.Empty(r.Problems);
        Assert.Contains("definitionsets.vrb", Assert.Single(r.Warnings)); // only its name
        _errors.Add(new ErrorEntry { Seq = 4, Message = $"Can't load project {TestMod.Id}" });
        Assert.Contains("Can't load project", Assert.Single((await Run()).Problems));
    }

    [Theory]
    [InlineData("Can't load Items/TestItem.def is broken", "Mod")]
    [InlineData(@"MyMod\Content\Items\TestItem.def: broken", "Mod")]
    [InlineData("Failed in MyMod/Items/TestItem.def", "Mod")]
    [InlineData(@"Can't load Vanilla\Content\Items\TestItem.def", "None")]
    [InlineData("Can't load Items/TestItem.def, see Vanilla/Other/B.def", "Unclear")]
    [InlineData("Items/TestItem.def is broken see Vanilla/Other/B.def", "Unclear")]
    [InlineData(@"C:\Game\GameData\Other Mod\Items\TestItem.def is broken", "None")]
    [InlineData("OtherMod/MyMod/A.def is broken", "None")]
    [InlineData("Something in MyMod", "Unclear")]
    [InlineData("Vanilla/A.def and aaaaaaaa-0000-4000-8000-000000000002", "Mod")]
    [InlineData("Items/TestItem.def failed\n  at A.B() in C:\\BuildAgent\\work\\Sources\\A.cs:line 5", "Mod")]
    [InlineData("Something else/other", "None")]
    public void Errors_are_the_mods_only_when_no_other_project_is_named(string message, string blame) =>
        Assert.Equal(blame, new ModErrors(ModFolder.Load(_mod)).Of(message).ToString());

    [Fact]
    public async Task An_item_the_player_cannot_take_is_skipped()
    {
        _special = r => r.Method == Methods.InventoryAdd ? JsonRpcResponse.Ok(r.Id, new InventoryChange { Note = "No room." }) : null;
        ModCheckEntry item = await Entry(TestMod.Item);
        Assert.Equal(ModCheckStatus.Skipped, item.Status);
        Assert.Contains("No room.", item.Reason);
        Assert.DoesNotContain(_agent.Seen, s => s.Method == Methods.InventoryRemove);
    }

    [Fact]
    public async Task A_game_that_dies_is_named_as_the_cause_and_the_rest_is_skipped()
    {
        // The stand-in stops listening in the middle of the first step.
        _special = r =>
        {
            if (r.Method == Methods.GridsCreate)
                _agent.Dispose();
            return null;
        };
        ModCheckResult r = await Run();
        Assert.False(r.Passed);
        Assert.Equal((Guid.Parse(TestMod.Block), ModCheckStatus.Failed), (r.Definitions[0].Guid, r.Definitions[0].Status));
        Assert.Contains("stopped answering", r.Definitions[0].Reason);
        Assert.Equal(2, r.Skipped);
    }

    [Fact]
    public async Task Refused_where_it_cannot_or_may_not_run()
    {
        async Task Refused(string message)
        {
            Assert.Contains(message, (await Assert.ThrowsAsync<ModException>(() => Run())).Message);
            Assert.DoesNotContain(_agent.Seen, s => s.Method is Methods.GridsCreate or Methods.InventoryAdd);
        }
        _paused = true;
        await Refused("paused");
        _active = [new() { Id = TestMod.Id, Source = ContentSources.Workshop }];
        await Refused("Workshop");
        _active = [];
        await Refused("not active");
        _world = new() { State = "loaded" };
        await Refused("The player opened this world");
        _world = new() { State = "menu" };
        await Refused("launch --mod");
        await Assert.ThrowsAsync<ModException>(() => ModCheck.RunAsync(_client, Path.Combine(_root, "none")));
    }

    [Fact]
    public async Task The_mcp_tool_answers_with_the_result()
    {
        string endpoint = Path.Combine(_root, "agent.json");
        EndpointFile.Write(_agent.Endpoint, endpoint);
        var tools = new ModTools(new GameSession(endpoint));
        JsonElement r = JsonDocument.Parse(await tools.Check(_mod, default)).RootElement;
        Assert.True(r.GetProperty("passed").GetBoolean());
        Assert.Equal("passed", r.GetProperty("definitions")[0].GetProperty("status").GetString());
        _active = [];
        Assert.Contains("game_launch with mods", (await Assert.ThrowsAsync<ToolException>(() => tools.Check(_mod, default))).Message);
        await Assert.ThrowsAsync<ToolException>(() => tools.Check("MyMod", default));
    }

    [Theory]
    [InlineData("Failed: Items\\\\A.def is bad", "Items/A.def", true)]
    [InlineData("in 'MYMOD'", "MyMod", true)]
    [InlineData("in MyMod2", "MyMod", false)]
    [InlineData("a MyMod2 and MyMod", "MyMod", true)]
    [InlineData("anything", "", false)]
    public void Names_in_log_lines(string message, string name, bool expected) => Assert.Equal(expected, ModMentions.Has(message, name));

    [Fact]
    public void Requests_are_checked()
    {
        Assert.Null(new ModsCheckParams { Definitions = { new() { Id = TestMod.Item, Kind = "item" } } }.Validate());
        Assert.NotNull(new ModsCheckParams { Definitions = { new() { Id = "x" } } }.Validate());
        Assert.NotNull(new ModsCheckParams { Definitions = { new() { Id = TestMod.Item, Kind = "x" } } }.Validate());
        Assert.NotNull(new GridCreateParams().Validate());
    }
}
