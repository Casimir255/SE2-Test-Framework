using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json.Nodes;
using SE2.TestFramework.Agent;
using SE2.TestFramework.Cli;
using SE2.TestFramework.Client;
using SE2.TestFramework.Loader;
using Xunit;

namespace SE2.TestFramework.Protocol.Tests;

internal static class NoRealSteam
{
    /// <summary>No test may see the loader of this PC, start Steam, or write to the real folder, also when it forgets to say so.</summary>
    [ModuleInitializer]
    internal static void Set() => SteamWay.Default = new SteamWay
    {
        Files = new LaunchFiles(Path.Combine(Path.GetTempPath(), $"se2t-none-{Guid.NewGuid():N}")),
        OpenUrl = url => throw new InvalidOperationException($"A test tried to open {url}."),
        IsGameRunning = () => false,
    };
}

/// <summary>A folder in the place of %LOCALAPPDATA%\se2-test-framework, with DLLs to load.</summary>
public abstract class LoaderFolder : IDisposable
{
    protected readonly string Dir = Directory.CreateTempSubdirectory("se2t-loader-").FullName;
    protected readonly LaunchFiles Files;
    protected DateTimeOffset Now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    protected LoaderFolder()
    {
        Files = new LaunchFiles(Path.Combine(Dir, "data"));
        Files.Protect();
        Directory.CreateDirectory(Files.LoaderFolder);
    }

    public virtual void Dispose()
    {
        try { Directory.Delete(Dir, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    protected string Dll(string name)
    {
        string path = Path.Combine(Dir, name);
        File.WriteAllText(path, name);
        return path;
    }

    protected LaunchRequest Request() => LaunchRequest.Create(Now) with { Agent = Dll("Agent.dll"), Plugins = [Dll("Plugin.dll")], Scenario = "EmptyWorld" };
}

[SupportedOSPlatform("windows")]
public sealed class LaunchRequestTests : LoaderFolder
{
    private (LaunchRequest? Request, string? Nonce, string? Problem) Claim() => LaunchRequest.Claim(Files, () => Now);

    private string[] Left => Directory.GetFiles(Files.Folder);

    private static FileSystemAccessRule Allow(WellKnownSidType who, FileSystemRights what) => new(new SecurityIdentifier(who, null), what, AccessControlType.Allow);

    [Fact]
    public void A_request_arrives_whole_and_once()
    {
        LaunchRequest sent = Request() with { ModDirs = [Dir], CrashReports = true };
        sent.Write(Files);
        var (got, nonce, problem) = Claim();
        Assert.Null(problem);
        Assert.Equal(sent.Nonce, nonce);
        Assert.Equivalent(sent, got, strict: true);
        Assert.Empty(Left);
        Assert.Equal((null, null, null), Claim());
    }

    [Fact]
    public async Task Only_one_of_many_gets_it()
    {
        for (int round = 0; round < 100; round++)
        {
            Request().Write(Files);
            using var go = new ManualResetEventSlim();
            var all = Enumerable.Range(0, 8).Select(_ => Task.Run(() => { go.Wait(); return Claim(); })).ToArray();
            go.Set();
            Assert.Single(await Task.WhenAll(all), r => r.Request != null);
        }
    }

    [Theory]
    [InlineData(119, null)]
    [InlineData(120, "expired")]
    [InlineData(86400, "expired")]
    [InlineData(-4, null)]
    [InlineData(-60, "future")]
    public void It_is_good_for_two_minutes(int secondsLater, string? problem)
    {
        Request().Write(Files);
        Now = Now.AddSeconds(secondsLater);
        var claim = Claim();
        Assert.Equal(problem == null, claim.Request != null);
        if (problem != null)
            Assert.Contains(problem, claim.Problem);
        Assert.Empty(Left);
    }

    [Theory]
    [InlineData("version", "1", "se2test setup")]
    [InlineData("version", "3", "se2test setup")]
    [InlineData("version", "0", "format 0")]
    [InlineData("nonce", "\"x\"", "no proper id")]
    [InlineData("expiresAt", "\"2026-12-21T13:00:00+00:00\"", "longer than allowed")]
    [InlineData("expiresAt", "\"2026-12-21T11:00:00+00:00\"", "longer than allowed")]
    [InlineData("plugins", "null", "incomplete")]
    [InlineData("plugins", "[null]", "empty")]
    [InlineData("plugins", "\"a.dll\"", "can't be read")]
    [InlineData("agent", "\"\"", "empty")]
    [InlineData("agent", "\"Agent.dll\"", "not a full path")]
    [InlineData("agent", "\"\\\\\\\\server\\\\share\\\\a.dll\"", "not a full path")]
    [InlineData("agent", "\"//server/share/a.dll\"", "not a full path")]
    [InlineData("agent", "\"\\\\\\\\?\\\\C:\\\\a.dll\"", "not a full path")]
    [InlineData("agent", "\"C:a.dll\"", "not a full path")]
    [InlineData("agent", "\"C:\\\\a.txt:b.dll\"", "not a full path")]
    [InlineData("agent", "\"C:\\\\x\\\\..\\\\a.dll\"", "not a plain full path")]
    [InlineData("agent", "\"C:\\\\no such folder\\\\a.dll\"", "There is no file")]
    [InlineData("agent", "\"C:\\\\Windows\\\\notepad.exe\"", "does not end in .dll")]
    [InlineData("modDirs", "[\"C:\\\\no such folder\"]", "There is no folder")]
    [InlineData("world", "\"Mine\"", "a world and a scenario")]
    [InlineData("scenario", "\" \"", "no proper world")]
    [InlineData("ownerPid", "0", "nobody waits")]
    [InlineData("ownerPid", "-5", "nobody waits")]
    [InlineData("ownerStartedAt", "\"2020-01-01T00:00:00+00:00\"", "nobody waits")]
    public void A_bad_request_is_deleted_and_says_why(string property, string value, string problem)
    {
        Request().Write(Files);
        JsonNode json = JsonNode.Parse(File.ReadAllText(Files.Request))!;
        json[property] = JsonNode.Parse(value);
        File.WriteAllText(Files.Request, json.ToJsonString());
        var claim = Claim();
        Assert.Null(claim.Request);
        Assert.Contains(problem, claim.Problem);
        Assert.Empty(Left);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{ \"version\": 1, ")]
    public void Garbage_is_deleted(string text)
    {
        File.WriteAllText(Files.Request, text);
        Assert.Contains("can't be read", Claim().Problem);
        Assert.Empty(Left);
    }

    [Fact]
    public void A_huge_file_is_not_read()
    {
        File.WriteAllText(Files.Request, new string(' ', LaunchRequest.MaxBytes + 1));
        Assert.Contains("too large", Claim().Problem);
        Assert.Empty(Left);
    }

    [Fact]
    public void A_killed_owner_makes_the_request_void()
    {
        LaunchRequest r;
        using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd", "/c pause") { CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true })!)
        {
            r = Request() with { OwnerPid = p.Id, OwnerStartedAt = p.StartTime };
            Assert.True(r.OwnerIsAlive());
            p.Kill();
            p.WaitForExit();
        }
        Assert.False(r.OwnerIsAlive());
        r.Write(Files);
        Assert.Contains("nobody waits", Claim().Problem);
        Assert.Empty(Left);
    }

    [Fact]
    public async Task Of_two_launches_at_once_only_one_waits()
    {
        for (int round = 0; round < 20; round++)
        {
            using var go = new ManualResetEventSlim();
            LaunchRequest[] all = [Request(), Request(), Request()];
            bool[] written = await Task.WhenAll(all.Select(r => Task.Run(() =>
            {
                go.Wait();
                try { r.Write(Files); return true; }
                catch (InvalidOperationException) { return false; }
            })).Append(Task.Run(() => { go.Set(); return false; })));
            Assert.Single(written, w => w);
            Assert.Equal(all[Array.IndexOf(written, true)].Nonce, Claim().Nonce);
        }
    }

    [Fact]
    public void Only_the_own_request_is_withdrawn()
    {
        LaunchRequest mine = Request(), other = Request();
        other.Write(Files);
        Assert.False(mine.Withdraw(Files));
        Assert.True(File.Exists(Files.Request));
        Assert.True(other.Withdraw(Files));
        Assert.Empty(Left);
        Assert.False(other.Withdraw(Files));
    }

    [Fact]
    public void A_folder_others_can_write_is_refused_until_it_is_protected()
    {
        Request().Write(Files);
        var folder = new DirectoryInfo(Files.Folder);
        DirectorySecurity rights = folder.GetAccessControl();
        rights.AddAccessRule(Allow(WellKnownSidType.WorldSid, FileSystemRights.CreateFiles));
        folder.SetAccessControl(rights);

        Assert.Contains("Others than you can change", Claim().Problem);
        Assert.True(File.Exists(Files.Request));
        Assert.Throws<InvalidOperationException>(() => Request().Write(Files));

        Files.Protect();
        Assert.Null(Files.FolderProblem());
        Assert.NotNull(Claim().Request);
    }

    [Fact]
    public void A_file_others_can_write_is_refused()
    {
        Request().Write(Files);
        var file = new FileInfo(Files.Request);
        FileSecurity rights = file.GetAccessControl();
        rights.AddAccessRule(Allow(WellKnownSidType.BuiltinUsersSid, FileSystemRights.Write));
        file.SetAccessControl(rights);
        Assert.Contains("Others than you can change", Claim().Problem);
        Assert.Empty(Left);
    }

    [Fact]
    public void Reading_by_others_is_fine()
    {
        var folder = new DirectoryInfo(Files.Folder);
        DirectorySecurity rights = folder.GetAccessControl();
        rights.AddAccessRule(Allow(WellKnownSidType.WorldSid, FileSystemRights.ReadAndExecute));
        folder.SetAccessControl(rights);
        Assert.Null(Files.FolderProblem());
    }

    [Fact]
    public void A_linked_folder_is_refused()
    {
        string link = Path.Combine(Dir, "link");
        // A junction needs no special rights, a symbolic link does.
        using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd", $"/c mklink /J \"{link}\" \"{Files.Folder}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!)
            p.WaitForExit();
        Assert.True(Directory.Exists(link));
        Assert.Contains("is a link", new LaunchFiles(link).FolderProblem());
        Directory.Delete(link);
    }

    [Theory]
    [InlineData(@"C:\Users\X\AppData\Local")]
    [InlineData(@"C:\Users\Jane Q. Doe\AppData\Local")]
    [InlineData(@"C:\Users\A & B (x86) %TEMP%\AppData\Local")]
    public void The_line_for_Steam_is_one_argument(string local)
    {
        var files = new LaunchFiles(Path.Combine(local, "se2-test-framework"));
        Assert.Equal($"\"-plugins:{local}\\se2-test-framework\\loader\\SE2.TestFramework.Loader.dll\"", files.LaunchOptionsLine);
        // Windows' own rules for splitting a command line, which .NET follows.
        Assert.Equal(["game.exe", $"-plugins:{files.LoaderDll}"], Split($"game.exe {files.LaunchOptionsLine}"));
        Assert.Equal([@"C:\Games (x86)\game.exe", $"-plugins:{files.LoaderDll}", "-other"], Split($"\"C:\\Games (x86)\\game.exe\" {files.LaunchOptionsLine} -other"));
    }

    [Fact]
    public void A_user_folder_the_game_would_split_is_refused() =>
        Assert.Contains("splits plugin paths", new LaunchFiles(@"C:\Users\a;b\se2-test-framework").FolderProblem());

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CommandLineToArgvW(string line, out int count);

    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint memory);

    private static string[] Split(string line)
    {
        nint argv = CommandLineToArgvW(line, out int count);
        try { return [.. Enumerable.Range(0, count).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * nint.Size))!)]; }
        finally { LocalFree(argv); }
    }
}

public sealed class LoaderRunTests : LoaderFolder
{
    private sealed class Game : ILoaderGame
    {
        public readonly List<string> Did = [];
        public Func<string, Exception?> Fails = _ => null;
        public Action<string>? Problem;
        public LoaderStart? AtAgent;

        public void Prepare(LaunchRequest request, Action<string> problem)
        {
            Problem = problem;
            Do("prepare");
        }

        public void Cancel() => Did.Add("cancel");

        public void AddFromArgument(string entry) => Do("argument " + entry);

        public void AddPlugin(string dll)
        {
            AtAgent ??= LoaderStart.Read();
            Do(Path.GetFileName(dll));
        }

        private void Do(string what)
        {
            Did.Add(what);
            if (Fails(what) is { } ex)
                throw new System.Reflection.TargetInvocationException(ex);
        }
    }

    private readonly Game _game = new();
    private readonly Dictionary<string, string?> _environment = new() { ["SteamAppId"] = "1133870" };

    public LoaderRunTests() => LoaderStart.Clear();

    public override void Dispose()
    {
        LoaderStart.Clear();
        base.Dispose();
    }

    private void Start(params string[] args) => LoaderRun.Start(Files, _game, args, k => _environment.GetValueOrDefault(k), () => Now);

    private string Log => File.Exists(Files.LoaderLog) ? File.ReadAllText(Files.LoaderLog) : "";

    private const string Loader = @"C:\l\SE2.TestFramework.Loader.dll";

    [Theory]
    [InlineData(null)]
    [InlineData("1133870")]
    public void Plugins_of_further_arguments_are_added_without_a_request(string? app)
    {
        _environment["SteamAppId"] = app;
        Start("game.exe", $"-plugins:{Loader};C:\\own.dll", "-start:Key 1", $@"-plugins:C:\agent.dll;{Loader};C:\OWN.dll", @"-plugins:C:\b.dll;C:\agent.dll", "-Plugins:no.dll");
        // Not the loader itself, not those the game adds, and none twice.
        Assert.Equal([@"argument C:\agent.dll", @"argument C:\b.dll"], _game.Did);
        Assert.Null(LoaderStart.Read());
        Assert.Equal("", Log);
    }

    [Fact]
    public void A_plugin_of_a_further_argument_that_throws_is_reported_through_the_agent()
    {
        string[] args = ["game.exe", $"-plugins:{Loader}", @"-plugins:C:\agent.dll;C:\bad.dll;C:\good.dll"];
        _game.Fails = did => did.EndsWith("bad.dll") ? new InvalidOperationException("ctor threw") : null;
        Start(args);
        Assert.Equal(3, _game.Did.Count);
        Assert.Contains("ctor threw", Log);
        var info = new StartInfo(args, LoaderStart.Read(), LoaderStart.ReadArgumentErrors());
        Assert.Contains("ctor threw", info.PluginError(@"C:\bad.dll"));
        Assert.Null(info.PluginError(@"C:\good.dll"));
        LoaderStart.PublishArgumentErrors(new());
    }

    [Fact]
    public void Without_a_request_it_touches_nothing()
    {
        Start("game.exe", $"-plugins:{Loader};C:\\own.dll", "-other");
        Assert.Empty(_game.Did);
        Assert.Null(LoaderStart.Read());
        Assert.Empty(Directory.GetFiles(Files.Folder, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void A_request_is_followed_once()
    {
        LaunchRequest r = Request();
        r.Write(Files);
        Start();
        Assert.Equal(["prepare", "Agent.dll", "Plugin.dll"], _game.Did);
        LaunchResult result = LaunchResult.TryRead(Files, r.Nonce)!;
        Assert.Equal((LaunchStates.Accepted, Environment.ProcessId), (result.State, result.Pid));
        // The agent's constructor can see it already.
        Assert.Equal(r.Nonce, _game.AtAgent!.Request.Nonce);
        Assert.Equivalent(r, LoaderStart.Read()!.Request);
        Assert.NotNull(new LoaderSetup(Files).LastRun());

        _game.Did.Clear();
        Start();
        Assert.Empty(_game.Did);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("480")]
    public void A_copy_that_will_hand_over_to_Steam_leaves_the_request(string? app)
    {
        LaunchRequest r = Request();
        r.Write(Files);
        _environment["SteamAppId"] = app;
        Start();
        Assert.Empty(_game.Did);
        Assert.Equal(LaunchStates.Waiting, LaunchResult.TryRead(Files, r.Nonce)!.State);

        _environment["SteamAppId"] = "1133870";
        Start();
        Assert.Equal(LaunchStates.Accepted, LaunchResult.TryRead(Files, r.Nonce)!.State);
    }

    [Fact]
    public void The_copy_that_sends_a_crash_report_leaves_it_too()
    {
        Request().Write(Files);
        _environment["RestartToReport"] = "1";
        Start();
        Assert.Empty(_game.Did);
        Assert.True(File.Exists(Files.Request));
    }

    [Fact]
    public void An_expired_request_changes_nothing_in_the_game()
    {
        LaunchRequest r = Request();
        r.Write(Files);
        Now = Now.AddMinutes(10);
        Start();
        Assert.Empty(_game.Did);
        Assert.Null(LoaderStart.Read());
        LaunchResult result = LaunchResult.TryRead(Files, r.Nonce)!;
        Assert.Equal(LaunchStates.Refused, result.State);
        Assert.Contains("expired", result.Message);
        Assert.Contains("expired", Log);
        Assert.False(File.Exists(Files.Request));
    }

    [Fact]
    public void Another_version_is_told_to_set_up_again()
    {
        LaunchRequest r = Request() with { Version = 7 };
        r.Write(Files);
        Start();
        Assert.Contains("se2test setup", LaunchResult.TryRead(Files, r.Nonce)!.Message);
        Assert.Empty(_game.Did);
    }

    [Theory]
    [InlineData("prepare")]
    [InlineData("Agent.dll")]
    public void When_the_settings_or_the_agent_fail_the_game_stays_as_it_was(string what)
    {
        LaunchRequest r = Request();
        r.Write(Files);
        _game.Fails = did => did == what ? new MissingFieldException("gone") : null;
        Start();
        Assert.Equal("cancel", _game.Did[^1]);
        Assert.DoesNotContain("Plugin.dll", _game.Did);
        Assert.Null(LoaderStart.Read());
        LaunchResult result = LaunchResult.TryRead(Files, r.Nonce)!;
        Assert.Equal(LaunchStates.Refused, result.State);
        Assert.Contains("MissingFieldException: gone", result.Message);
    }

    [Fact]
    public void A_plugin_that_fails_is_reported_through_the_agent()
    {
        LaunchRequest r = Request();
        r.Write(Files);
        _game.Fails = did => did == "Plugin.dll" ? new InvalidOperationException("ctor threw") : null;
        Start();
        Assert.Equal(LaunchStates.Accepted, LaunchResult.TryRead(Files, r.Nonce)!.State);
        Assert.Contains("ctor threw", new StartInfo([], LoaderStart.Read()).PluginError(r.Plugins[0]));
    }

    [Fact]
    public void A_setting_that_fails_later_reaches_the_agent()
    {
        Request().Write(Files);
        Start();
        Assert.Null(LoaderStart.Read()!.Problem);
        _game.Problem!("Reports to Keen could not be switched off");
        Assert.Equal("Reports to Keen could not be switched off", LoaderStart.Read()!.Problem);
        Assert.Contains("Reports to Keen could not", Log);
    }

    [Fact]
    public void It_never_throws()
    {
        Request().Write(Files);
        LoaderRun.Start(Files, _game, [], _ => throw new InvalidOperationException(), () => Now);
        LoaderRun.Start(Files, _game, [], k => _environment.GetValueOrDefault(k), () => throw new InvalidOperationException());
        LoaderRun.Start(new LaunchFiles("?:|"), _game, [null!], _ => null, () => Now);
    }

    [Fact]
    public void The_log_does_not_grow_for_ever()
    {
        File.WriteAllLines(Files.LoaderLog, Enumerable.Repeat(new string('x', 100), 2000));
        new LoaderLog(Files, () => Now).Write("two\r\nlines");
        string[] lines = File.ReadAllLines(Files.LoaderLog);
        Assert.Equal(101, lines.Length);
        Assert.EndsWith("two lines", lines[^1]);
    }
}

public class StartInfoTests
{
    private static LoaderStart Loaded(LaunchRequest r) => new() { Request = r };

    [Fact]
    public void The_plugins_come_from_the_request_and_the_loader_is_not_one()
    {
        string[] argv = ["game.exe", @"-plugins:C:\l\SE2.TestFramework.Loader.dll;C:\own.dll"];
        var start = new StartInfo(argv, Loaded(new LaunchRequest { Agent = @"C:\agent.dll", Plugins = [@"C:\a.dll", @"C:\OWN.dll"] }));
        Assert.Equal([@"C:\agent.dll", @"C:\a.dll", @"C:\OWN.dll"], start.Plugins());
        Assert.Equal([@"C:\agent.dll", @"C:\b.dll"], new StartInfo(["game.exe", @"-plugins:C:\agent.dll;C:\b.dll", @"-plugins:C:\c.dll"], null).Plugins());
        Assert.Empty(new StartInfo(["game.exe"], null).Plugins());
    }

    [Fact]
    public void With_the_loader_first_the_other_plugin_arguments_count_too()
    {
        // The loader adds what the game leaves out.
        Assert.Equal([@"C:\own.dll", @"C:\agent.dll", @"C:\b.dll"], new StartInfo(
            ["game.exe", @"-plugins:C:\l\SE2.TestFramework.Loader.dll;C:\own.dll", @"-plugins:C:\agent.dll;C:\b.dll"], null).Plugins());
        // Without it the game reads the first only.
        Assert.Equal([@"C:\agent.dll"], new StartInfo(
            ["game.exe", @"-plugins:C:\agent.dll", @"-plugins:C:\l\SE2.TestFramework.Loader.dll;C:\own.dll"], null).Plugins());
    }

    [Fact]
    public void Mod_folders_come_from_both()
    {
        string[] argv = ["game.exe", @"-globalProjectDirs:C:\mods;D:\x"];
        Assert.Equal([@"C:\mods", @"D:\x"], new StartInfo(argv, null).ModFolders());
        Assert.Equal([@"E:\m", @"C:\mods", @"D:\x"], new StartInfo(argv, Loaded(new LaunchRequest { ModDirs = [@"E:\m"] })).ModFolders());
    }

    [Fact]
    public void A_world_that_comes_up_by_itself_is_never_the_agents_after_the_loader()
    {
        string[] argv = ["game.exe", "-noAutosave", "-start:Key 1"];
        Assert.True(new StartInfo(argv, null).IsBootWorld("Key 1"));
        Assert.False(new StartInfo(argv, Loaded(new LaunchRequest { World = "Key 1" })).IsBootWorld("Key 1"));
    }
}

public class StartProblemsTests
{
    [Fact]
    public void A_missing_protection_refuses_every_world_for_good()
    {
        var problems = new StartProblems();
        problems.BeforeLoad();
        problems.NotSafe("The guard is off.");
        for (int i = 0; i < 2; i++)
            Assert.Contains("The guard is off.", Assert.Throws<RpcException>(problems.BeforeLoad).Message);
        problems.NotLoaded("other");
        Assert.Contains("The guard is off.", problems.Text);
    }

    [Fact]
    public void A_world_that_did_not_load_is_forgotten_with_the_next()
    {
        var problems = new StartProblems();
        problems.NotLoaded("no such save");
        Assert.Contains("no such save", problems.Text);
        problems.BeforeLoad();
        Assert.Null(problems.Text);
    }
}

public sealed class LoaderSetupTests : LoaderFolder
{
    private readonly StringWriter _out = new();
    private LoaderSetup Setup => new(Files);

    [Fact]
    public void Setup_prints_the_line_and_can_be_repeated()
    {
        Directory.Delete(Files.Folder, recursive: true);
        string dll = Dll("built.dll");
        Assert.Equal(0, Program.InstallSetup(Setup, dll, _out));
        Assert.Contains(Environment.NewLine + Files.LaunchOptionsLine + Environment.NewLine, _out.ToString());
        Assert.Contains("--remove", _out.ToString());
        Assert.Equal(File.ReadAllBytes(dll), File.ReadAllBytes(Files.LoaderDll));
        Assert.Null(Files.FolderProblem());

        Assert.False(Setup.Install(dll));
        File.WriteAllText(dll, "newer");
        Assert.True(Setup.Install(dll));
        Assert.Equal("newer", File.ReadAllText(Files.LoaderDll));
        Assert.Equal([Files.LaunchOptionsFile, Files.LoaderDll], Directory.GetFiles(Files.LoaderFolder).Order());
    }

    [Fact]
    public void The_line_is_in_a_file_with_every_letter()
    {
        var files = new LaunchFiles(Path.Combine(Dir, "Жанна 山田"));
        files.Protect();
        Program.InstallSetup(new LoaderSetup(files), Dll("built.dll"), _out);
        Assert.Contains(files.LaunchOptionsFile, _out.ToString());
        Assert.Equal(files.LaunchOptionsLine, File.ReadAllText(files.LaunchOptionsFile).Trim());
        Assert.Equal([0xEF, 0xBB, 0xBF], File.ReadAllBytes(files.LaunchOptionsFile)[..3]);
    }

    [Fact]
    public void Setup_again_makes_an_unchanged_loader_current()
    {
        string agent = Path.Combine(Dir, "src", "SE2.TestFramework.Agent"), protocol = Path.Combine(Dir, "src", "SE2.TestFramework.Protocol");
        Directory.CreateDirectory(LoaderSetup.ProjectDir(agent));
        Directory.CreateDirectory(protocol);
        string source = Path.Combine(protocol, "LaunchRequest.cs"), dll = Dll("built.dll");
        Assert.False(Setup.IsOutdated(agent));
        Setup.Install(dll);
        File.WriteAllText(source, "");
        File.SetLastWriteTimeUtc(Files.LoaderDll, DateTime.UtcNow.AddHours(-1));
        Assert.True(Setup.IsOutdated(agent));
        Assert.False(Setup.Install(dll));
        Assert.False(Setup.IsOutdated(agent));
    }

    [Fact]
    public void A_locked_loader_stays_and_says_to_close_the_game()
    {
        string dll = Dll("built.dll");
        Setup.Install(dll);
        File.WriteAllText(dll, "newer");
        using (File.Open(Files.LoaderDll, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Contains("close Space Engineers 2", Assert.Throws<LaunchException>(() => Setup.Install(dll)).Message);
            Assert.Contains("Close Space Engineers 2", Assert.Throws<LaunchException>(() => Setup.Remove()).Message);
        }
        Assert.Equal("built.dll", File.ReadAllText(Files.LoaderDll));
        Assert.Equal([Files.LaunchOptionsFile, Files.LoaderDll], Directory.GetFiles(Files.LoaderFolder).Order());
    }

    [Fact]
    public void Check_tells_whether_it_is_there_and_was_used()
    {
        Assert.Equal(1, Program.CheckSetup(Setup, null, _out));
        Assert.Contains("not installed", _out.ToString());

        Setup.Install(Dll("built.dll"));
        Assert.Equal(0, Program.CheckSetup(Setup, null, _out));
        Assert.Contains("No run has gone through it yet", _out.ToString());

        var log = new LoaderLog(Files, () => Now);
        log.Write(LaunchStates.Accepted);
        log.Write("refused: The request has expired");
        Assert.Equal(0, Program.CheckSetup(Setup, null, _out));
        Assert.Contains("Last run through it: 2026-12-21 12:00:00Z", _out.ToString());
        Assert.Contains("Last line of its log: 2026-12-21 12:00:00Z", _out.ToString());
    }

    [Fact]
    public void Remove_deletes_the_loader_only_and_warns()
    {
        Setup.Install(Dll("built.dll"));
        string endpoint = Path.Combine(Files.Folder, "agent.json");
        File.WriteAllText(endpoint, "{}");
        // Nobody to ask, or no.
        Assert.Equal(1, Program.RemoveSetup(Setup, false, null, _out));
        Assert.Contains("--yes", _out.ToString());
        Assert.Equal(1, Program.RemoveSetup(Setup, false, () => "", _out));
        Assert.True(Setup.Installed);
        Assert.Equal(0, Program.RemoveSetup(Setup, false, () => "Yes ", _out));
        Assert.False(Directory.Exists(Files.LoaderFolder));
        Assert.True(File.Exists(endpoint));
        Assert.Contains(Files.LaunchOptionsLine, _out.ToString());
        Assert.Contains("closes", _out.ToString());
        Assert.Equal(0, Program.RemoveSetup(Setup, true, null, _out));
    }

    [Fact]
    public void The_loader_project_is_next_to_the_agents() =>
        Assert.Equal(@"C:\r\src\SE2.TestFramework.Loader\bin\Release\SE2.TestFramework.Loader.dll", LoaderSetup.BuiltDll(@"C:\r\src\SE2.TestFramework.Agent\"));
}
