using System.Text.Json;

namespace SE2.TestFramework.Mods;

public enum ModDefinitionKind { Other, Block, Item, Prefab }

/// <summary>One definition of a mod.</summary>
public sealed record ModDefinition
{
    /// <summary>The GUID other files use for it. For a partial definition, the one in its .meta file. Empty if the file has none.</summary>
    public required Guid Guid { get; init; }

    /// <summary>The full type name as in the file, for example Keen.Game2...ItemDefinitionObjectBuilder.</summary>
    public required string Type { get; init; }

    /// <summary>Path relative to the mod folder.</summary>
    public required string File { get; init; }

    public required ModDefinitionKind Kind { get; init; }

    /// <summary>The name players see: the English text if the mod has it, else the text key as written. Null if the file has none.</summary>
    public string? DisplayName { get; init; }

    /// <summary>For a partial definition: the definition it changes or copies.</summary>
    public Guid? BaseGuid { get; init; }

    /// <summary>A partial definition that changes <see cref="BaseGuid"/> itself, so it is no definition of its own.</summary>
    public bool IsOverride { get; init; }
}

/// <summary>A content mod's folder: its project file and its definitions. Doesn't need the game.</summary>
public sealed class ModFolder
{
    private const string ProjectData = "Keen.VRage.Core.Project.VRageProjectData";

    internal sealed record Source(string Path, string Relative, JsonFile Json);

    private readonly List<ModProblem> _problems = [];

    /// <summary>Full path of the mod folder.</summary>
    public string Folder { get; }

    /// <summary>Path of the .vrgproj file, or null.</summary>
    public string? ProjectFile { get; private set; }

    public string? Name { get; private set; }

    /// <summary>The project's GUID: the mod id that <c>se2test mods</c> lists.</summary>
    public Guid? ProjectId { get; private set; }

    /// <summary>As the project file has it. The game doesn't load a mod without one.</summary>
    public string? Version { get; private set; }

    /// <summary>Mod for a mod, as the project file has it.</summary>
    public string? ProjectType { get; private set; }

    public IReadOnlyList<ModDefinition> Definitions { get; private set; } = [];

    /// <summary>What was wrong with files that could not be read. <see cref="ModLint"/> finds more.</summary>
    public IReadOnlyList<ModProblem> Problems => _problems;

    /// <summary>The folder with the files the mod's author edits: Assets, or Content in a mod that comes without them.</summary>
    internal string Root { get; }
    internal bool HasAssets { get; }
    internal List<Source> Files { get; } = [];
    internal Dictionary<string, (Source File, Guid? Guid)> Metas { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal List<Guid> Dependencies { get; } = [];
    internal IReadOnlyList<string> Dlls { get; }
    internal IReadOnlyList<string> Scripts { get; }

    private ModFolder(string folder)
    {
        Folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        string assets = Path.Combine(Folder, "Assets");
        HasAssets = Directory.Exists(assets) && All(assets).Any();
        Root = HasAssets ? assets : Path.Combine(Folder, "Content");
        ReadProject();
        ReadFiles();
        string scripts = Path.Combine(Folder, "Scripts");
        Scripts = Directory.Exists(scripts) ? [.. All(scripts).Where(f => Has(f, ".cs"))] : [];
        Dlls = [.. All(Folder).Where(f => Has(f, ".dll"))];
    }

    /// <summary>Reads a mod folder. Broken files are left out and listed in <see cref="Problems"/>.</summary>
    /// <param name="folder">The folder with the .vrgproj file.</param>
    /// <param name="game">With it, blocks, items and prefabs are recognized by their type's base types, else by type name.</param>
    public static ModFolder Load(string folder, GameContent? game = null)
    {
        if (!Directory.Exists(folder))
            throw new DirectoryNotFoundException($"No such folder: {folder}");
        var mod = new ModFolder(folder);
        mod.Definitions = mod.ReadDefinitions(game?.Types);
        return mod;
    }

    internal static bool Has(string file, string extension) => file.EndsWith(extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>All files below a folder. Goes into each real folder once, however many links (junctions) lead to it.</summary>
    internal static List<string> All(string folder)
    {
        var files = new List<string>();
        string root = RealPath(folder);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Links come last, so that files keep the path of their real folder if that is in here too.
        var folders = new Stack<(string Path, string Real)>([(folder, root)]);
        var links = new Queue<string>();
        while (folders.Count > 0 || links.Count > 0)
        {
            if (!folders.TryPop(out var next))
            {
                string link = links.Dequeue();
                next = (link, RealPath(link));
                // A link to a folder above would bring in the mod's other folders again.
                if ((root + Path.DirectorySeparatorChar).StartsWith(Path.TrimEndingDirectorySeparator(next.Real) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    continue;
            }
            if (!seen.Add(next.Real))
                continue;
            try
            {
                foreach (FileSystemInfo entry in new DirectoryInfo(next.Path).EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.None }))
                    if (entry is not DirectoryInfo)
                        files.Add(entry.FullName);
                    else if (entry.Name is ".editor" or ".git")
                        continue; // The editor's own data is not part of the mod.
                    else if (entry.LinkTarget != null)
                        links.Enqueue(entry.FullName);
                    else
                        folders.Push((entry.FullName, Path.Combine(next.Real, entry.Name)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // for example a link that leads nowhere
        }
        files.Sort(StringComparer.OrdinalIgnoreCase);
        return files;
    }

    /// <summary>The path without links in any part of it.</summary>
    private static string RealPath(string path, int depth = 0)
    {
        path = Path.GetFullPath(path);
        if (Path.GetDirectoryName(path) is not { } parent)
            return path;
        string real = Path.Combine(RealPath(parent, depth), Path.GetFileName(path));
        try
        {
            // The depth ends links that lead to each other.
            return depth < 40 && Directory.ResolveLinkTarget(real, returnFinalTarget: false) is { } target ? RealPath(target.FullName, depth + 1) : real;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return real;
        }
    }

    internal string Relative(string path) => Path.GetRelativePath(Folder, path);

    private void ReadProject()
    {
        // The game compares the extension with case.
        var projects = Directory.EnumerateFiles(Folder).Where(f => Has(f, ".vrgproj")).Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (projects.Count == 0)
        {
            Add(ModCodes.NoProject, Folder, null, "No .vrgproj file here, so the game doesn't see a mod. Give the folder that contains it.");
            return;
        }
        ProjectFile = projects[0];
        if (projects.Count > 1)
            Add(ModCodes.SeveralProjects, projects[1], null, $"The folder has {projects.Count} .vrgproj files ({string.Join(", ", projects.Select(Path.GetFileName))}). It must have one.");
        else if (!ProjectFile.EndsWith(".vrgproj", StringComparison.Ordinal))
            Add(ModCodes.Case, ProjectFile, null, "The extension must be written .vrgproj, in lower case.");

        if (Read(ProjectFile, ModCodes.BadProject) is not { } json)
            return;
        JsonValue? value = json.Root["$Value"];
        string? type = json.Root.String("$Type");
        if (value is not { IsObject: true } || type == null || type[(type.IndexOf(':') + 1)..] != ProjectData)
        {
            Add(ModCodes.BadProject, ProjectFile, 1, $"Not a project file: $Type must be VRage:{ProjectData}, with a $Value.");
            return;
        }
        Name = value.String("Name");
        Version = value.String("Version");
        ProjectType = value.String("Type");
        JsonValue? id = value["ProjectID"];
        if (Guid.TryParse(id?.String("Guid"), out Guid guid) && guid != Guid.Empty)
            ProjectId = guid;
        else
            Add(ModCodes.BadProject, ProjectFile, json.LineOf(id ?? value), "ProjectID has no valid Guid. The game finds mods by it.");
        foreach (JsonValue d in value["ProjectDependencies"]?.Items ?? [])
            if (Guid.TryParse(d.String("Guid"), out Guid dependency))
                Dependencies.Add(dependency);
    }

    private void ReadFiles()
    {
        if (!Directory.Exists(Root))
            return;
        foreach (string path in All(Root))
        {
            bool meta = Has(path, ".meta");
            if (!meta && !Has(path, ".def") && !Has(path, ".partialdef") && !Has(path, ".loc-texts"))
                continue;
            if (Read(path, ModCodes.BadJson) is not { } json)
                continue;
            var file = new Source(path, Relative(path), json);
            if (meta)
                Metas[path[..^".meta".Length]] = (file, Guid.TryParse(json.Root["$Value"]?.String("AssetID"), out Guid id) ? id : null);
            else
                Files.Add(file);
        }
    }

    private JsonFile? Read(string path, string code)
    {
        try
        {
            return JsonFile.Read(path);
        }
        catch (JsonFileException ex)
        {
            Add(code, path, ex.Line, ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Add(code, path, null, "Can't be read: " + ex.Message);
        }
        return null;
    }

    private void Add(string code, string path, int? line, string message) =>
        _problems.Add(new ModProblem(code == ModCodes.Case ? ModSeverity.Warning : ModSeverity.Error, code, path == Folder ? "." : Relative(path), line, message));

    private List<ModDefinition> ReadDefinitions(TypeCatalog? types)
    {
        var texts = Texts();
        var found = new List<ModDefinition>();
        foreach (Source file in Files)
        {
            JsonValue? value = file.Json.Root["$Value"];
            if (Has(file.Path, ".loc-texts") || value is not { IsObject: true })
                continue;
            string? type = file.Json.Root.String("$Type");
            Guid? own = Metas.GetValueOrDefault(file.Path).Guid;
            Guid? basedOn = null;
            bool isOverride = false;
            if (Has(file.Path, ".partialdef"))
            {
                type = value.String("DefinitionType") is { } d ? d + "ObjectBuilder" : null;
                basedOn = Guid.TryParse(value.String("BaseDefinition"), out Guid b) ? b : null;
                isOverride = value.String("PartialDefinitionKind") != "Copy";
                value = value["Manipulator"] ?? value;
                own ??= Guid.TryParse(value.String("Guid"), out Guid copy) ? copy : null;
            }
            else if (Guid.TryParse(value.String("Guid"), out Guid guid))
                own = guid;
            if (type == null)
                continue;
            type = type[(type.IndexOf(':') + 1)..];
            string? name = value.String("DisplayName") ?? value["UIData"]?.String("Name");
            found.Add(new ModDefinition
            {
                Guid = own ?? Guid.Empty,
                Type = type,
                File = file.Relative,
                Kind = KindOf(type, types),
                DisplayName = string.IsNullOrEmpty(name) ? null : texts.GetValueOrDefault(name, name),
                BaseGuid = basedOn,
                IsOverride = isOverride,
            });
        }
        return found;
    }

    private Dictionary<string, string> Texts()
    {
        var texts = new Dictionary<string, string>();
        foreach (Source file in Files.Where(f => Has(f.Path, ".loc-texts")).OrderBy(f => f.Path.Contains("en-US", StringComparison.OrdinalIgnoreCase) ? 0 : 1))
            foreach (var (key, _, text) in file.Json.Root.Members)
                if (text.Kind == JsonValueKind.String)
                    texts.TryAdd(key, text.Text);
        return texts;
    }

    private static ModDefinitionKind KindOf(string type, TypeCatalog? types)
    {
        bool Is(string wanted) => types?.Resolve(type) is { } known ? types.IsA(known, wanted + "ObjectBuilder") : type == wanted + "ObjectBuilder";
        return Is("Keen.Game2.Simulation.WorldObjects.CubeBlocks.CubeBlockDefinition") ? ModDefinitionKind.Block
            : Is("Keen.Game2.Simulation.WorldObjects.Items.ItemDefinition") ? ModDefinitionKind.Item
            : Is("Keen.VRage.Core.Game.Definitions.PrefabDefinition") ? ModDefinitionKind.Prefab
            : ModDefinitionKind.Other;
    }
}
