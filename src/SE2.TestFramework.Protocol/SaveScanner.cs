using System.Text.Json;

namespace SE2.TestFramework.Protocol;

/// <summary>
/// Lists saves, scenarios and blueprints from disk (plain .NET, no game types). Used by the agent, and before a launch.
/// Layout on 4.1.1.97:
///   saves:     %APPDATA%\SpaceEngineers2\AppData\SaveGames\&lt;container id&gt;\.container-info
///              (JSON, $Value.Meta.DisplayName), container id = folder name
///   scenarios: &lt;SE2 root&gt;\GameData\Vanilla\Worlds\&lt;name&gt; (the game mounts each as "$Content:&lt;name&gt;")
/// </summary>
public static class SaveScanner
{
    public static string DefaultSavesDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers2", "AppData", "SaveGames");

    /// <summary>The game exe lives in &lt;root&gt;\Game2; content worlds are in &lt;root&gt;\GameData\Vanilla\Worlds.</summary>
    public static string DefaultScenariosDir(string game2Dir) =>
        Path.GetFullPath(Path.Combine(game2Dir, "..", "GameData", "Vanilla", "Worlds"));

    public static List<WorldInfo> ListSaves(string savesDir)
    {
        var list = new List<WorldInfo>();
        if (!Directory.Exists(savesDir))
            return list;
        foreach (var dir in Directory.EnumerateDirectories(savesDir))
        {
            string key = Path.GetFileName(dir);
            if (key.StartsWith('.'))
                continue;
            string info = Path.Combine(dir, ".container-info");
            if (!File.Exists(info))
                continue;
            list.Add(new WorldInfo
            {
                Kind = "save",
                Key = key,
                Name = ReadDisplayName(info) ?? key,
                LastModified = LastWrite(dir),
            });
        }
        return list.OrderByDescending(w => w.LastModified).ToList();
    }

    public static List<WorldInfo> ListScenarios(string scenariosDir)
    {
        var list = new List<WorldInfo>();
        if (!Directory.Exists(scenariosDir))
            return list;
        foreach (var dir in Directory.EnumerateDirectories(scenariosDir))
        {
            string key = Path.GetFileName(dir);
            // Editor sources and retired worlds ship alongside the playable ones.
            if (key.EndsWith("_OBSOLETE", StringComparison.OrdinalIgnoreCase) || key.EndsWith("Source", StringComparison.OrdinalIgnoreCase))
                continue;
            list.Add(new WorldInfo { Kind = "scenario", Key = key, Name = key });
        }
        return list.OrderBy(w => w.Key, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static string DefaultBlueprintsDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers2", "AppData", "Blueprints");

    /// <summary>
    /// Local blueprints: Blueprints\&lt;container id&gt;\.container-info, a ContainerInfo&lt;BlueprintMetadata&gt;
    /// ($Value.Meta.BaseMetadata.Title, BlockCount, PCU). Workshop blueprints come from Game\WorldSetup.cs.
    /// </summary>
    public static List<BlueprintInfo> ListBlueprints(string blueprintsDir)
    {
        var list = new List<BlueprintInfo>();
        if (!Directory.Exists(blueprintsDir))
            return list;
        foreach (var dir in Directory.EnumerateDirectories(blueprintsDir))
        {
            string key = Path.GetFileName(dir);
            string info = Path.Combine(dir, ".container-info");
            if (key.StartsWith('.') || !File.Exists(info))
                continue;
            var (title, blocks, pcu) = ReadBlueprintMeta(info);
            list.Add(new BlueprintInfo
            {
                Key = key,
                Name = string.IsNullOrEmpty(title) ? key : title,
                Blocks = blocks,
                Pcu = pcu,
                LastModified = Directory.GetLastWriteTimeUtc(dir),
            });
        }
        return list.OrderBy(b => b.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static BlueprintInfo? FindBlueprint(IEnumerable<BlueprintInfo> blueprints, string keyOrName) =>
        blueprints.FirstOrDefault(b => b.Key.Equals(keyOrName, StringComparison.OrdinalIgnoreCase))
        ?? blueprints.FirstOrDefault(b => b.Name.Equals(keyOrName, StringComparison.OrdinalIgnoreCase));

    internal static (string? Title, int? Blocks, int? Pcu) ReadBlueprintMeta(string containerInfoPath)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(containerInfoPath));
            if (!doc.RootElement.TryGetProperty("$Value", out var v) || !v.TryGetProperty("Meta", out var meta))
                return (null, null, null);
            string? title = meta.TryGetProperty("BaseMetadata", out var b) && b.ValueKind == JsonValueKind.Object
                && b.TryGetProperty("Title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            return (title, Int(meta, "BlockCount"), Int(meta, "PCU"));
        }
        catch (Exception) { return (null, null, null); }

        static int? Int(JsonElement e, string name) =>
            e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out int i) ? i : null;
    }

    /// <summary>Finds an entry by key or display name (case-insensitive).</summary>
    public static WorldInfo? Find(IEnumerable<WorldInfo> worlds, string keyOrName) =>
        worlds.FirstOrDefault(w => w.Key.Equals(keyOrName, StringComparison.OrdinalIgnoreCase))
        ?? worlds.FirstOrDefault(w => w.Name.Equals(keyOrName, StringComparison.OrdinalIgnoreCase));

    internal static string? ReadDisplayName(string containerInfoPath)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(containerInfoPath));
            if (doc.RootElement.TryGetProperty("$Value", out var v)
                && v.TryGetProperty("Meta", out var meta)
                && meta.TryGetProperty("DisplayName", out var name)
                && name.ValueKind == JsonValueKind.String)
                return name.GetString();
        }
        catch (Exception) { /* unreadable: fall back to the folder name */ }
        return null;
    }

    private static DateTimeOffset LastWrite(string dir)
    {
        var save = Path.Combine(dir, "savegame.vrb");
        return File.Exists(save) ? File.GetLastWriteTimeUtc(save) : Directory.GetLastWriteTimeUtc(dir);
    }
}
