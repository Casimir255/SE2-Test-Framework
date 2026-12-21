using System.Text.Json;
using SE2.TestFramework.Client;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Mods;

/// <summary>A mod can't be started with, or not checked in this world. The message says what to do.</summary>
public sealed class ModException(string message) : InvalidOperationException(message);

/// <summary>
/// Starts the game so that it finds mod folders, and loads a world with them. Writes nothing: the game gets the folders to
/// look in as an argument (-globalProjectDirs:) for this run only, and the VRage Hub's own list of local mods
/// (Temp\LocalMods\ModIndex) is only read. The game itself creates an empty Content folder in a project without one, also
/// in projects next to the mod.
/// </summary>
public sealed class ModLaunch
{
    public const string DefaultScenario = "EmptyWorld";

    private sealed record Project(string Folder, string Name, Guid Id);

    private readonly List<Project> _mods = [];
    private readonly List<string> _warnings = [];

    /// <summary>The folders that hold the mod folders.</summary>
    public IReadOnlyList<string> SearchDirs { get; private set; } = [];

    /// <summary>The mods as world.load and world.create take them.</summary>
    public IReadOnlyList<string> Mods => [.. _mods.Select(m => $"{ContentSources.Local}:{m.Id}")];

    /// <summary>Things that don't stop the launch, for the person who started it.</summary>
    public IReadOnlyList<string> Warnings => _warnings;

    /// <summary>Checks the mods before the game starts. Throws a <see cref="ModException"/> if the game would not load them.</summary>
    /// <param name="folders">Mod folders, the ones with the .vrgproj file.</param>
    /// <param name="skipLint">Start also when <see cref="ModLint"/> finds errors, or the mod is not built.</param>
    public static ModLaunch Prepare(IEnumerable<string> folders, bool skipLint = false, string? gameFolder = null) =>
        Prepare(folders, skipLint, gameFolder ?? GameFolder.Find(), DefaultModIndex);

    internal static string DefaultModIndex =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers2", "Temp", "LocalMods", "ModIndex");

    internal static ModLaunch Prepare(IEnumerable<string> folders, bool skipLint, string? gameFolder, string modIndex)
    {
        var launch = new ModLaunch();
        GameContent? game = skipLint || gameFolder == null ? null : GameContent.Load(gameFolder);
        foreach (string folder in folders)
            launch.Add(folder, skipLint, game);
        launch.SearchDirs = [.. launch._mods.Select(m => Path.GetDirectoryName(m.Folder)!).Distinct(StringComparer.OrdinalIgnoreCase)];
        launch.CheckOnlyOne(gameFolder, modIndex);
        return launch;
    }

    private void Add(string folder, bool skipLint, GameContent? game)
    {
        if (!Directory.Exists(folder))
            throw new ModException($"No such mod folder: {folder}");
        ModFolder mod = ModFolder.Load(folder);
        string name = Path.GetFileName(mod.Folder);
        if (mod.ProjectFile == null || mod.ProjectId is not { } id)
            throw new ModException($"{mod.Folder} is not a mod: {string.Join(" ", mod.Problems.Select(p => p.Message).DefaultIfEmpty("its project file has no id."))}");
        if (!skipLint)
        {
            ModLintResult lint = ModLint.Check(mod.Folder, game, wantsGame: true);
            var errors = lint.Errors.ToList();
            if (errors.Count > 0)
                throw new ModException($"{name} has {errors.Count} errors (skip the lint to start anyway):{Environment.NewLine}{string.Join(Environment.NewLine, errors)}");
            if (lint.Problems.FirstOrDefault(p => p.Code == ModCodes.NotBuilt) is { } notBuilt)
                throw new ModException($"{name}: {notBuilt.Message} (Skip the lint to start anyway.)");
        }
        // The game looks for <folder>\<folder's name>.vrgproj.
        if (!name.Equals(Path.GetFileNameWithoutExtension(mod.ProjectFile), StringComparison.OrdinalIgnoreCase))
            throw new ModException($"The game only finds a mod whose folder is named like its project file: rename {mod.Folder} to {Path.GetFileNameWithoutExtension(mod.ProjectFile)}, or the other way round.");
        if (mod.ProjectType != "Mod")
            throw new ModException($"{mod.ProjectFile} is not a mod: its Type is '{mod.ProjectType}', and must be Mod.");
        if (mod.Version == null)
            throw new ModException($"{mod.ProjectFile} has no Version, so the game can't load it. Add one, for example 1.0.0.0.");
        if (Path.GetDirectoryName(mod.Folder) is not { } parent || Path.GetPathRoot(mod.Folder) == parent)
            throw new ModException($"{mod.Folder} is directly on the drive. Put the mod folder into another folder, for example {Path.Combine(Path.GetPathRoot(mod.Folder)!, "Mods", name)}.");
        if (parent.Contains(';'))
            throw new ModException($"The game splits folders at ';', so it can't find a mod in {parent}");
        if (IsStale(mod))
            _warnings.Add($"{name}: Assets has changed since the mod was built. The game loads the built Content.");
        if (!_mods.Any(m => Same(m.Folder, mod.Folder)))
            _mods.Add(new Project(mod.Folder, name, id));
    }

    /// <summary>When the newest file of the built Content was written. Null: not built.</summary>
    internal static DateTimeOffset? BuiltAt(ModFolder mod)
    {
        string content = Path.Combine(mod.Folder, "Content");
        var times = Directory.Exists(content) ? ModFolder.All(content).Select(File.GetLastWriteTimeUtc).ToList() : [];
        return times.Count == 0 ? null : new DateTimeOffset(times.Max());
    }

    internal static bool IsStale(ModFolder mod)
    {
        string built = Path.Combine(mod.Folder, "Content", "definitionsets.vrb");
        return mod.HasAssets && File.Exists(built)
            && ModFolder.All(mod.Root).Any(f => File.GetLastWriteTimeUtc(f) > File.GetLastWriteTimeUtc(built));
    }

    /// <summary>The game takes the first project it finds with an id, so a second one could be loaded instead of the mod.</summary>
    private void CheckOnlyOne(string? gameFolder, string modIndex)
    {
        var places = SearchDirs.Concat(IndexedDirs(modIndex));
        if (gameFolder != null)
            places = places.Append(Path.Combine(gameFolder, "GameData"));
        var known = _mods.Concat(places.Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists).SelectMany(ProjectsIn)).ToList();
        foreach (Project mod in _mods)
            if (known.FirstOrDefault(k => k.Id == mod.Id && !Same(k.Folder, mod.Folder)) is { } other)
                throw new ModException($"{mod.Folder} and {other.Folder} have the same project id {mod.Id}, so the game could load the wrong one. Move one of them away, or give the copy an id of its own.");
    }

    private static IEnumerable<Project> ProjectsIn(string dir)
    {
        foreach (string folder in Directory.EnumerateDirectories(dir, "*", new EnumerationOptions { IgnoreInaccessible = true }))
        {
            string name = Path.GetFileName(folder), file = Path.Combine(folder, name + ".vrgproj");
            if (ReadJson(file) is { } json && json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty("$Value", out var value) && value.ValueKind == JsonValueKind.Object
                && value.TryGetProperty("ProjectID", out var project) && project.ValueKind == JsonValueKind.Object
                && project.TryGetProperty("Guid", out var id) && id.ValueKind == JsonValueKind.String && Guid.TryParse(id.GetString(), out Guid guid))
                yield return new Project(folder, name, guid);
        }
    }

    /// <summary>The folders that hold the projects in the Hub's list. Every text that is a project file's path counts, whatever the list's layout.</summary>
    private static IEnumerable<string> IndexedDirs(string modIndex)
    {
        if (ReadJson(modIndex) is not { } json)
            return [];
        return Texts(json.RootElement)
            .Where(t => t.EndsWith(".vrgproj", StringComparison.OrdinalIgnoreCase) && Path.IsPathFullyQualified(t))
            .Select(t => Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(t)))).OfType<string>().ToList();

        static IEnumerable<string> Texts(JsonElement e) => e.ValueKind switch
        {
            JsonValueKind.String => [e.GetString()!],
            JsonValueKind.Array => e.EnumerateArray().SelectMany(Texts),
            JsonValueKind.Object => e.EnumerateObject().SelectMany(p => Texts(p.Value)),
            _ => [],
        };
    }

    private static JsonDocument? ReadJson(string file)
    {
        try
        {
            return File.Exists(file)
                ? JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip })
                : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The options to start the game with. It starts into its menu, because its own arguments for a world can't name mods.
    /// Load the world with <see cref="LoadWorldAsync"/> once the agent answers.
    /// </summary>
    public LaunchOptions Options(LaunchOptions options) => options with { ModSearchDirs = [.. SearchDirs], Scenario = null, World = null };

    /// <summary>
    /// Loads the world with the mods, autosave off, and waits until the player is in it. Fails if a mod is not active in it,
    /// and with a <see cref="TimeoutException"/> at the deadline. The game goes on loading then.
    /// </summary>
    public async Task LoadWorldAsync(Se2Client client, string? scenario, string? save, DateTime deadline, CancellationToken ct = default)
    {
        string world = save != null ? $"the save '{save}'" : $"the scenario '{scenario ?? DefaultScenario}'";
        TimeSpan left = deadline - DateTime.UtcNow;
        if (left <= TimeSpan.Zero)
            throw new TimeoutException($"The game is up, but no time was left to load {world} with the mods {string.Join(", ", Mods)}, so no world is loaded. Load it now.");
        using var time = CancellationTokenSource.CreateLinkedTokenSource(ct);
        time.CancelAfter(left);
        try
        {
            if (save != null)
                await client.LoadWorldAsync(new WorldLoadParams { Save = save, Mods = [.. Mods] }, time.Token).ConfigureAwait(false);
            else
                await client.CreateWorldAsync(new WorldCreateParams { Scenario = scenario ?? DefaultScenario, Mods = [.. Mods] }, time.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"The game did not load {world} with the mods in time. It may still be loading, or show an error dialog: look at the game window.");
        }
        await GameLauncher.WaitForWorldAsync(client, deadline, ct).ConfigureAwait(false);
    }
}
