using Keen.Game2.Client.GameSystems.Blueprints;
using Keen.Game2.Simulation.GameSystems.Player;
using Keen.VRage.Core;
using Keen.VRage.Core.EngineComponents;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Project;
using Keen.VRage.Core.Services;
using Keen.VRage.Core.Services.Data;
using Keen.VRage.Core.Services.Extensions;
using Keen.VRage.Core.Worlds;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Serialization;
using Keen.VRage.Library.Serialization.Migrations;
using Keen.VRage.Library.Utils;
using SE2.TestFramework.Protocol;
using SE2Core;
using Steamworks;
using static Keen.VRage.Library.Threading.TaskExtensions;
using KeenTask = Keen.VRage.Library.Threading.Task;
using Version = System.Version;

namespace SE2.TestFramework.Agent.Game;

/// <summary>
/// Game mode, content mods and Workshop blueprints. Verified against 4.1.1.97 by decompile:
///   Mode: GameModeSessionComponent on both sessions. The game's own SurvivalDebugScreen sets CreativeGlobal, and calls
///   SetCreative(identity, value) on the client session for one player.
///   Mods: WorldLoadArgs.OverrideModList (GameAppComponent.TransitionToGame) wins over the save's own list, for scenarios too.
///   The loaded world's list is the session service ModList (GameDataLoaderComponent.ConfigureSession), absent without mods.
///   Local mods: the VRage Hub writes Temp\LocalMods\ModIndex; the game searches the folders that hold those projects,
///   the folders in its argument -globalProjectDirs:, and the folder that holds the Vanilla project, for &lt;name&gt;\&lt;name&gt;.vrgproj (LocalMods.Mount, LocalProjectLocator).
///   Workshop: only Steam in this build. The game refreshes the subscriptions at startup; ListMods and
///   EnumerateUGCContainersAsync read that cache. Nothing here refreshes, subscribes or downloads.
///   Loading a Workshop blueprint skips the download when Steam says "installed, no update" (DownloadItem). For a mod the
///   game always asks Steam to check the item (force: true), which has nothing to fetch in that state. So that state is
///   required here, also for the mods that a mod depends on.
/// </summary>
internal static class WorldSetup
{
    private const string NotReady = "Steam has not downloaded it, or an update is waiting. Let Steam finish, then try again.";
    private static readonly TimeSpan ModeTimeout = TimeSpan.FromSeconds(10);
    /// <summary>The first ticks after a load can be slow.</summary>
    private static readonly TimeSpan AfterLoadTimeout = TimeSpan.FromSeconds(60);

    // ---------------- mode ----------------

    /// <summary>Server or client tick, on that session.</summary>
    private static GameModeSessionComponent ModeOf(Session session) =>
        session.SessionComponents.TryGet<GameModeSessionComponent>()
        ?? throw new RpcException(ErrorCodes.FeatureUnavailable, "The session has no GameModeSessionComponent.");

    private static WorldModeResult ReadMode(Session session)
    {
        var mode = ModeOf(session);
        return new WorldModeResult
        {
            Mode = mode.CreativeGlobal ? WorldModes.Creative : WorldModes.Survival,
            CreativePlayers = mode.CreativeOwners?.Count ?? 0,
        };
    }

    private static Session Client() => Sessions.Client ?? throw new RpcException(ErrorCodes.NoWorldLoaded, "No client session.");

    public static async Task<WorldModeResult> ModeAsync(string? wanted, TimeSpan? tickTimeout = null)
    {
        var before = await Dispatch.OnServerTick(() => ReadMode(AgentMethods.Server()), tickTimeout);
        if (wanted == null)
            return before;

        bool creative = WorldModes.IsCreative(wanted);
        if (!creative && before.CreativePlayers > 0)
            await Dispatch.OnClientTick(() =>
            {
                var mode = ModeOf(Client());
                foreach (var player in mode.CreativeOwners.ToArray())
                    mode.SetCreative(player, false).Task.SkipWait();
                return true;
            }, tickTimeout);
        await Dispatch.OnServerTick(() => { ModeOf(AgentMethods.Server()).CreativeGlobal = creative; return true; }, tickTimeout);
        Log.Write($"world.mode: {wanted} (was {before.Mode}, {before.CreativePlayers} creative player(s))");

        bool Holds(WorldModeResult r) => r.Mode == (creative ? WorldModes.Creative : WorldModes.Survival) && (creative || r.CreativePlayers == 0);
        var until = DateTime.UtcNow + ModeTimeout;
        while (true)
        {
            await Task.Delay(100);
            var server = await Dispatch.OnServerTick(() => ReadMode(AgentMethods.Server()), tickTimeout);
            var client = await Dispatch.OnClientTick(() => ReadMode(Client()), tickTimeout);
            if (Holds(server) && Holds(client))
                return server;
            if (DateTime.UtcNow < until)
                continue;
            if (Holds(server))
                return server with { Note = "The server has the mode, but the client doesn't show it yet (is the simulation paused?)." };
            throw new RpcException(ErrorCodes.EngineTimeout,
                $"The mode did not become {wanted}: the world is in {server.Mode}, with {server.CreativePlayers} player(s) in creative by themselves (is the simulation paused?).");
        }
    }

    // ---------------- mods ----------------

    /// <summary>A mod with what the game needs to load it.</summary>
    private sealed record KnownMod(ModInfo Info, VRageProjectID Project, Version? Version)
    {
        /// <summary>Projects it needs. Null: not read yet (Workshop).</summary>
        public List<VRageProjectID>? Dependencies { get; init; }
    }

    public static async Task<ModsListResult> ListModsAsync()
    {
        var (mods, note) = await Dispatch.OnEngine(Scan);
        List<ModInfo>? active = Sessions.WorldLoaded ? await Dispatch.OnServerTick(() => ActiveMods(AgentMethods.Server())) : null;
        var infos = mods.Select(m => m.Info).OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var unavailable = infos.Where(m => m.Problem != null).ToList();
        return new ModsListResult
        {
            Available = infos.Where(m => m.Problem == null).ToList(),
            Unavailable = unavailable.Count > 0 ? unavailable : null,
            Active = active,
            Note = note,
        };
    }

    /// <summary>The named mods as the game's list, or an error before anything is loaded. Empty: a world without mods.</summary>
    public static Task<ModList> ResolveModsAsync(List<string> wanted) => Dispatch.OnEngine(() =>
    {
        if (wanted.Count == 0)
            return new ModList { Records = [] };
        var (known, _) = Scan();
        var picked = ModFinder.Resolve(known.Select(m => m.Info).ToList(), wanted)
            .Select(info => known.First(m => ReferenceEquals(m.Info, info))).ToList();
        CheckDependencies(picked, known);
        return new ModList
        {
            Records = picked.Select(m => new ModList.ModRecord { Project = m.Project, Version = m.Version!, DisplayName = m.Info.Name }).ToArray(),
        };
    });

    /// <summary>After a load: the mods are really there.</summary>
    public static async Task<List<ModInfo>> VerifyModsAsync(ModList wanted)
    {
        var active = await Dispatch.OnServerTick(() => ActiveMods(AgentMethods.Server()), AfterLoadTimeout);
        var missing = wanted.Records.Where(r => active.All(a => a.Id != r.Project.Guid.ToString())).Select(r => r.DisplayName).ToList();
        return missing.Count == 0 ? active
            : throw new RpcException(ErrorCodes.InternalError, $"The world loaded, but without {string.Join(", ", missing)} (see the game log).");
    }

    public static async Task<WorldModeResult> ModeAfterLoadAsync(string mode)
    {
        try { return await ModeAsync(mode, AfterLoadTimeout); }
        catch (RpcException ex) { throw new RpcException(ex.Code, $"The world loaded, but setting its mode failed: {ex.Message}"); }
    }

    /// <summary>Server tick.</summary>
    private static List<ModInfo> ActiveMods(Session server) =>
        (server.ExternalServices.TryGet<ModList>()?.Records ?? []).Select(r => Info(r.Project, r.DisplayName, r.Version)).ToList();

    private static ModInfo Info(VRageProjectID project, string? name, Version? version) => new()
    {
        Id = project.Guid.ToString(),
        Name = string.IsNullOrEmpty(name) ? project.Guid.ToString() : name,
        Version = version?.ToString(),
        Source = string.IsNullOrEmpty(project.ServiceId) ? ContentSources.Local : ContentSources.Workshop,
        WorkshopId = WorkshopItem(project)?.ToString(),
    };

    /// <summary>The Steam item of a project, or null for a local one.</summary>
    private static ulong? WorkshopItem(VRageProjectID project)
    {
        if (string.IsNullOrEmpty(project.ServiceId))
            return null;
#pragma warning disable CS0618 // The game's own Steam locator reads ModId too (TrySearchProjectIdAsync).
        return project.ModId is { } id ? UGCHelper.ULongFromGuid(id.Id) : null;
#pragma warning restore CS0618
    }

    /// <summary>Engine thread.</summary>
    private static (List<KnownMod> Mods, string? Note) Scan()
    {
        var mods = new List<KnownMod>();
        var notes = new List<string>();
        ScanLocal(mods, notes);
        if (Steam() is not { IsActive: true } steam)
            notes.Add("Steam is offline, so Workshop mods are not listed.");
        else
            foreach (ModMetadata mod in steam.ListMods())
            {
                ulong item = UGCHelper.ULongFromGuid(mod.Id.Id);
                var info = Info(mod.ProjectID, mod.BaseMetadata?.Title, mod.Version) with
                {
                    WorkshopId = item.ToString(),
                    Problem = IsDownloaded(item) ? null : NotReady,
                };
                mods.Add(new KnownMod(info, mod.ProjectID, mod.Version));
            }
        return (mods, notes.Count > 0 ? string.Join(' ', notes) : null);
    }

    private static void ScanLocal(List<KnownMod> mods, List<string> notes)
    {
        // Next to the Vanilla project, where the game looks too.
        var folders = new List<string> { Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "GameData")) };
        // Those of "se2test launch --mod".
        folders.AddRange(StartInfo.Current.ModFolders());
        string index = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers2", "Temp", "LocalMods", "ModIndex");
        if (File.Exists(index))
        {
            try
            {
                using var stream = File.OpenRead(index);
                var known = SerializationHelper.Deserialize<ModIndex>(new SerializationContext(stream));
                folders.AddRange(known.Projects.Values.Select(Path.GetDirectoryName).OfType<string>());
                using var process = System.Diagnostics.Process.GetCurrentProcess();
                if (File.GetLastWriteTimeUtc(index) > process.StartTime.ToUniversalTime())
                    notes.Add("The local mod index changed after the game started: restart the game if a new mod does not load.");
            }
            catch (Exception ex) when (ex is not (TypeLoadException or MissingMemberException))
            {
                Log.Write($"mods: can't read {index}: {ex.Message}");
                notes.Add($"The local mod index could not be read: {ex.Message}");
            }
        }

        foreach (string folder in folders.Select(Path.TrimEndingDirectorySeparator).Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists))
            foreach (string path in Directory.EnumerateDirectories(folder))
            {
                string file = VRageProjectCommon.FolderToProjectFilePath(path);
                if (!File.Exists(file))
                    continue;
                try
                {
                    var data = ReadProject(file);
                    if (data.Type != ProjectType.Mod)
                        continue;
                    // As LocalProjectLocator does: it compares the whole id, and "" is the local service.
                    VRageProjectID id = data.ProjectID;
                    id.ServiceId = "";
                    mods.Add(new KnownMod(Info(id, data.Name, data.Version) with { Path = path, Problem = data.Version == null ? "Its project file has no version." : null }, id, data.Version) { Dependencies = data.ProjectDependencies });
                }
                catch (Exception ex) when (ex is not (TypeLoadException or MissingMemberException))
                {
                    var broken = new ModInfo { Name = Path.GetFileName(path), Path = path, Problem = $"Its project file can't be read: {ex.Message}" };
                    mods.Add(new KnownMod(broken, default, null));
                }
            }
    }

    /// <summary>LocalProjectLocator.GetProject without its side effect (it creates a Content folder).</summary>
    private static VRageProjectData ReadProject(string file)
    {
        using var stream = File.OpenRead(file);
        return SerializationHelper.Deserialize<VRageProjectData>(new SerializationContext(stream, new MigrationsContext()));
    }

    /// <summary>The game loads dependencies by itself, and would download a missing one from the Workshop.</summary>
    private static void CheckDependencies(List<KnownMod> picked, List<KnownMod> known)
    {
        var loaded = Singleton<VRageCore>.Instance.Engine.SingleOrDefault<IProjectManager>()?.LoadedProjects.Select(p => p.Data.ProjectID.Guid).ToHashSet();
        var seen = new HashSet<Guid>();
        var open = new Stack<(string Name, VRageProjectID Project, List<VRageProjectID>? Dependencies)>(
            picked.Select(m => (m.Info.Name, m.Project, m.Dependencies)));
        while (open.TryPop(out var mod))
        {
            if (!seen.Add(mod.Project.Guid))
                continue;
            foreach (VRageProjectID need in mod.Dependencies ?? DownloadedDependencies(mod.Name, mod.Project))
            {
                if (string.IsNullOrEmpty(need.ServiceId))
                {
                    if (known.FirstOrDefault(k => k.Info.Source == ContentSources.Local && k.Info.Problem == null && k.Project.Guid == need.Guid) is { } local)
                        open.Push((local.Info.Name, local.Project, local.Dependencies));
                    else if (loaded != null && !loaded.Contains(need.Guid))
                        throw new RpcException(ErrorCodes.NotFound, $"'{mod.Name}' needs project {need.Guid}, which is not on this computer.");
                }
                else if (need.ServiceId == GameServiceNames.ServiceSteam.String && WorkshopItem(need) is { } item
                    && Steam() is { IsActive: true } && IsDownloaded(item))
                    open.Push(($"Workshop item {item}", need, null));
                else
                    throw new RpcException(ErrorCodes.NotFound,
                        $"'{mod.Name}' needs {need.ServiceId} item {WorkshopItem(need)?.ToString() ?? need.Guid.ToString()}, which is not downloaded or not up to date.");
            }
        }
    }

    private static List<VRageProjectID> DownloadedDependencies(string name, VRageProjectID project)
    {
        string? file = WorkshopItem(project) is { } item && InstallFolder(item) is { } folder
            ? Directory.EnumerateFiles(folder, "*" + VRageProjectCommon.VRAGE_PROJECT_FILE).FirstOrDefault() : null;
        return file != null ? ReadProject(file).ProjectDependencies
            : throw new RpcException(ErrorCodes.InvalidParams, $"The download of '{name}' has no project file.");
    }

    // ---------------- Workshop ----------------

    /// <summary>Engine thread.</summary>
    private static IUGCArbiterService? Arbiter() => Singleton<VRageCore>.Instance.Engine.SingleOrDefault<IUGCArbiterService>();

    private static IUGCService? Steam() => Arbiter()?.TryGetServiceByName(GameServiceNames.ServiceSteam);

    /// <summary>Steam's local state of an item (no network). Only while the Steam service is active.</summary>
    private static bool IsDownloaded(ulong item)
    {
        var state = (EItemState)SteamUGC.GetItemState(new PublishedFileId_t(item));
        const EItemState busy = EItemState.k_EItemStateNeedsUpdate | EItemState.k_EItemStateDownloading | EItemState.k_EItemStateDownloadPending;
        return (state & EItemState.k_EItemStateInstalled) != 0 && (state & busy) == 0;
    }

    private static string? InstallFolder(ulong item) =>
        SteamUGC.GetItemInstallInfo(new PublishedFileId_t(item), out _, out string folder, 1024, out _) && Directory.Exists(folder) ? folder : null;

    /// <summary>A subscribed Workshop blueprint, and what the game needs to load it.</summary>
    private sealed record WorkshopBlueprint(BlueprintInfo Info, UGCItemId Item, bool Downloaded);

    /// <summary>The blueprints the player is subscribed to, as of the game's last refresh. Empty while Steam is offline.</summary>
    private static async Task<List<WorkshopBlueprint>> WorkshopBlueprintsAsync()
    {
        var tcs = new TaskCompletionSource<List<WorkshopBlueprint>>(TaskCreationOptions.RunContinuationsAsynchronously);
        await Dispatch.OnEngine(() =>
        {
            if (Arbiter() is { } arbiter && Steam() is { IsActive: true })
                ReadWorkshopKeen(arbiter, tcs).SkipWait();
            else
                tcs.TrySetResult([]);
            return true;
        });
        try { return await tcs.Task.WaitAsync(TimeSpan.FromSeconds(15)); }
        catch (TimeoutException) { throw new RpcException(ErrorCodes.EngineTimeout, "Timed out reading the Workshop blueprints."); }
    }

    private static async KeenTask ReadWorkshopKeen(IUGCArbiterService arbiter, TaskCompletionSource<List<WorkshopBlueprint>> tcs)
    {
        try
        {
            await KeenTask.SetLifetime(arbiter);
            var list = new List<WorkshopBlueprint>();
            await foreach (var container in arbiter.EnumerateUGCContainersAsync<BlueprintMetadata>(true, GameServiceNames.ServiceSteam))
            {
                // Not external: a copy among the player's own blueprints, which the local list has.
                if (!container.IsExternal || container.Id.TryGetUGCIdForContainer() is not { } id || id.ServiceName != GameServiceNames.ServiceSteam)
                    continue;
                string key = container.Id.ToString();
                string? title = container.Meta.BaseMetadata?.Title;
                ulong item = UGCHelper.ULongFromGuid(id.Id);
                list.Add(new WorkshopBlueprint(new BlueprintInfo
                {
                    Key = key,
                    Name = string.IsNullOrEmpty(title) ? key : title,
                    Blocks = container.Meta.BlockCount,
                    Pcu = container.Meta.PCU,
                    Source = ContentSources.Workshop,
                    WorkshopId = item.ToString(),
                }, id, IsDownloaded(item)));
            }
            tcs.TrySetResult(list.OrderBy(b => b.Info.Name, StringComparer.OrdinalIgnoreCase).ToList());
        }
        catch (Exception ex)
        {
            tcs.TrySetException(new RpcException(ErrorCodes.InternalError, $"Reading the Workshop blueprints failed: {ex.Message}"));
        }
    }

    /// <summary>Local blueprints, then the downloaded Workshop ones. A Workshop problem never hides the local ones.</summary>
    public static async Task<List<BlueprintInfo>> ListBlueprintsAsync()
    {
        var list = SaveScanner.ListBlueprints(SaveScanner.DefaultBlueprintsDir);
        try
        {
            var workshop = await WorkshopBlueprintsAsync();
            list.AddRange(workshop.Where(b => b.Downloaded && list.All(l => l.Key != b.Info.Key)).Select(b => b.Info).ToList());
        }
        catch (Exception ex)
        {
            Log.Write($"blueprints.list: Workshop blueprints left out: {ex.Message}");
        }
        return list;
    }

    /// <summary>By key, Workshop id or name; local ones first. The item is null for a local one.</summary>
    public static async Task<(string Key, UGCItemId? Item)> FindBlueprintAsync(string wanted)
    {
        if (SaveScanner.FindBlueprint(SaveScanner.ListBlueprints(SaveScanner.DefaultBlueprintsDir), wanted) is { } local)
            return (local.Key, null);
        var workshop = await WorkshopBlueprintsAsync();
        var info = workshop.FirstOrDefault(b => b.Info.WorkshopId == wanted)?.Info
            ?? SaveScanner.FindBlueprint(workshop.OrderByDescending(b => b.Downloaded).Select(b => b.Info), wanted)
            ?? throw new RpcException(ErrorCodes.NotFound, $"No blueprint '{wanted}'. See blueprints.list.");
        var found = workshop.First(b => ReferenceEquals(b.Info, info));
        return found.Downloaded ? (info.Key, found.Item)
            : throw new RpcException(ErrorCodes.InvalidParams, $"Workshop blueprint '{info.Name}' can't be spawned: {NotReady}");
    }
}
