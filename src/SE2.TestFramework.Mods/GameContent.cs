using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SE2.TestFramework.Mods;

/// <summary>
/// What a mod can refer to in the installed game: its types, definitions and assets. Read from the files, never by
/// loading the game's DLLs. Building it takes some seconds, so it is kept in %LOCALAPPDATA%\se2-test-framework, one
/// file per game build. Nothing is written to the game's folder.
/// </summary>
public sealed class GameContent
{
    // Change it when the content of the index changes.
    private const int Format = 1;

    private static readonly ConcurrentDictionary<string, Lazy<GameContent>> Loaded = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The folders with the game's own content, relative to the game folder.</summary>
    private static readonly string[] ContentFolders = [@"GameData\Vanilla\Content", @"VRage\GameData\Engine\Content"];

    /// <summary>The SpaceEngineers2 folder.</summary>
    public string Folder { get; }

    /// <summary>The game's build, for example 4.1.1.97.</summary>
    public string Version { get; }

    internal TypeCatalog Types { get; }

    internal IEnumerable<string> ContentRoots => ContentFolders.Select(f => Path.Combine(Folder, f));

    /// <summary>Every definition of the game: GUID -> its $Type without the bundle.</summary>
    internal Dictionary<Guid, string> Definitions { get; }

    /// <summary>Every file of the game that has a GUID (definitions too): GUID -> path below its Content folder.</summary>
    internal Dictionary<Guid, string> Assets { get; }

    internal sealed class Index
    {
        public string Key { get; set; } = "";
        public TypeCatalog Types { get; set; } = new();
        public Dictionary<Guid, string> Definitions { get; set; } = [];
        public Dictionary<Guid, string> Assets { get; set; } = [];
    }

    internal GameContent(string folder, string version, Index index)
    {
        Folder = folder;
        Version = version;
        Types = index.Types;
        Definitions = index.Definitions;
        Assets = index.Assets;
    }

    /// <summary>Reads the game in this folder (the SpaceEngineers2 folder). Throws <see cref="DirectoryNotFoundException"/> if it isn't one.</summary>
    public static GameContent Load(string folder)
    {
        string game = GameFolder.At(folder) ?? throw new DirectoryNotFoundException($"Not a Space Engineers 2 folder (no Game2 and GameData in it): {folder}");
        var content = Loaded.GetOrAdd(game, g => new(() => Open(g, CacheFolder)));
        try
        {
            return content.Value;
        }
        catch
        {
            Loaded.TryRemove(game, out _); // try again next time
            throw;
        }
    }

    private static string CacheFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "se2-test-framework");

    internal static GameContent Open(string game, string cacheFolder)
    {
        string dll = Path.Combine(game, "Game2", "Game2.Simulation.dll");
        string version = FileVersionInfo.GetVersionInfo(dll).FileVersion ?? "unknown";
        // The build number alone would miss a repaired or changed install.
        string key = $"{Format}|{game.ToLowerInvariant()}|{Stamp(dll)}|" + string.Join('|', ContentFolders.Select(f => Stamp(Path.Combine(game, f, "contentcache.vrb"))));
        string file = Path.Combine(cacheFolder, $"mod-index-{version}.json.gz");
        Index? index = ReadCache(file, key);
        if (index == null)
        {
            index = Build(game);
            index.Key = key;
            // A DLL that is only locked now would be missing in every later run.
            if (index.Types.Unreadable.Count == 0)
                WriteCache(file, index);
        }
        return new GameContent(game, version, index);
    }

    private static string Stamp(string path) => new FileInfo(path) is { Exists: true } f ? $"{f.Length}-{f.LastWriteTimeUtc.Ticks}" : "none";

    private static Index? ReadCache(string file, string key)
    {
        try
        {
            using var stream = new GZipStream(File.OpenRead(file), CompressionMode.Decompress);
            var index = JsonSerializer.Deserialize<Index>(stream);
            return index?.Key == key ? index : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            return null;
        }
    }

    private static void WriteCache(string file, Index index)
    {
        string temp = file + "." + Environment.ProcessId + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using (var stream = new GZipStream(File.Create(temp), CompressionLevel.Fastest))
                JsonSerializer.Serialize(stream, index);
            File.Move(temp, file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Only slower next time.
            try { File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private static Index Build(string game)
    {
        var index = new Index { Types = TypeCatalog.Read(Directory.EnumerateFiles(Path.Combine(game, "Game2"), "*.dll"), Path.Combine(game, "Game2"), bundledOnly: true) };
        foreach (string content in ContentFolders.Select(f => Path.Combine(game, f)).Where(Directory.Exists))
        {
            var definitions = new ConcurrentDictionary<Guid, string>();
            Parallel.ForEach(Directory.EnumerateFiles(content, "*.def", SearchOption.AllDirectories), path =>
            {
                try
                {
                    JsonValue root = JsonFile.Read(path).Root;
                    if (root.String("$Type") is { } type && Guid.TryParse(root["$Value"]?.String("Guid"), out Guid guid))
                        definitions.TryAdd(guid, type[(type.IndexOf(':') + 1)..]);
                }
                catch (JsonFileException) { }
            });
            foreach (var (guid, type) in definitions)
                index.Definitions.TryAdd(guid, type);
            string cache = Path.Combine(content, "contentcache.vrb");
            if (File.Exists(cache))
                ReadAssets(File.ReadAllBytes(cache), index.Assets);
        }
        return index;
    }

    /// <summary>
    /// The list of assets in a contentcache.vrb. In the build this was written for, an entry is the GUID as text, a
    /// byte, the length of the path and the path, all text in UTF-16. The file has the GUIDs in other places too;
    /// only the ones with a path after them count.
    /// </summary>
    internal static void ReadAssets(byte[] file, Dictionary<Guid, string> assets)
    {
        ReadOnlySpan<byte> mark = Encoding.Unicode.GetBytes("{G}");
        const int guidBytes = 36 * 2;
        for (int at = 0; ; at += mark.Length)
        {
            int next = file.AsSpan(at).IndexOf(mark);
            if (next < 0)
                return;
            at += next;
            int guidAt = at + mark.Length, lengthAt = guidAt + guidBytes + 1, pathAt = lengthAt + 4;
            if (pathAt > file.Length)
                return;
            int length = BitConverter.ToInt32(file, lengthAt);
            if (length is <= 0 or > 2000 || length % 2 != 0 || pathAt + length > file.Length
                || !Guid.TryParseExact(Encoding.Unicode.GetString(file, guidAt, guidBytes), "D", out Guid guid))
                continue;
            string path = Encoding.Unicode.GetString(file, pathAt, length);
            if (Path.HasExtension(path) && !path.StartsWith('{') && !path.Any(char.IsControl))
                assets.TryAdd(guid, path);
        }
    }
}
