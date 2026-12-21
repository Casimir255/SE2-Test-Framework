using System.Reflection;
using System.Text.Json;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Filesystem;
using Keen.VRage.Library.Filesystem.ContentCache;
using Keen.VRage.Library.Memory;
using Keen.VRage.Library.Serialization;
using Keen.VRage.Library.Utils;

namespace SampleMod.Build;

/// <summary>
/// What Keen's content builder does for a plain definition: the .def goes to Content unchanged, definitionsets.vrb lists
/// it, and contentcache.vrb says which file a GUID is in. Changes to the game's definitions (PartialDefinitionDiff),
/// models and textures need the real builder, which comes with the editor.
/// </summary>
internal static class ContentBuilder
{
    private const string Suffix = "ObjectBuilder";

    public static string Build(string mod, string[] assemblies)
    {
        string projectFile = Path.Combine(mod, Path.GetFileName(mod) + ".vrgproj");
        string project = Value(projectFile, out _).GetProperty("ProjectID").GetProperty("Guid").GetGuid().ToString();
        string assets = Path.Combine(mod, "Assets"), content = Path.Combine(mod, "Content");

        // Everything is read first, so a mistake leaves the old Content as it was.
        var definitions = new List<DefinitionLoadingData>();
        var files = new List<(string From, string Path, Guid Guid)>();
        foreach (string file in Directory.EnumerateFiles(assets, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            string path = Path.GetRelativePath(assets, file);
            if (file.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!file.EndsWith(".def", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"{path}: only .def files can be built here.");
            JsonElement value = Value(file, out string type);
            type = type[(type.IndexOf(':') + 1)..];
            if (!type.EndsWith("Definition" + Suffix, StringComparison.Ordinal))
                throw new InvalidDataException($"{path}: {type} can't be built here, only plain definitions.");
            type = type[..^Suffix.Length];
            Type definition = assemblies.Select(a => Assembly.Load(a).GetType(type)).FirstOrDefault(t => t != null)
                ?? throw new InvalidDataException($"{path}: the game has no type {type}.");
            Guid guid = value.GetProperty("Guid").GetGuid();
            definitions.Add(new DefinitionLoadingData.Builder { Guid = guid, Type = definition }.Build());
            files.Add((file, path, guid));
        }

        // The library's reader and writer want this on the thread they run on.
        BumpAllocator.Instance.Initialize();
        var sets = new DefinitionSetCollection();
        // The set that Assets.meta names. The game loads this one with a world.
        sets.DefinitionSets.Add("World", new DefinitionList(definitions.ToArray()));
        var cache = new ContentBlobData
        {
            Mapping = [.. files.Select(f => new ResourceHandleFileHandlePair { ResourceHandle = new ResourceHandle(f.Guid), FileHandle = Handle(Path.Combine(project, f.Path)) })],
        };

        foreach (var (from, path, _) in files)
        {
            string to = Path.Combine(content, path);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(from, to, overwrite: true);
        }
        Write(Path.Combine(content, "definitionsets.vrb"), sets);
        Write(Path.Combine(content, "contentcache.vrb"), cache, MountPath(project));
        return $"{Path.GetFileName(mod)}: {files.Count} definitions written to {content}";
    }

    private static JsonElement Value(string file, out string type)
    {
        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(file));
        type = json.RootElement.GetProperty("$Type").GetString()!;
        return json.RootElement.GetProperty("$Value").Clone();
    }

    private static void Write<T>(string file, T value, params object[] services)
    {
        using FileStream stream = File.Create(file);
        SerializationHelper.Serialize(new SerializationContext(stream, file, ServiceLocatorContext.Builder.Create(services)), in value, SerializerFormat.Binary);
    }

    // Both are internal in the game's library.

    private static FileHandle Handle(string path) =>
        (FileHandle)typeof(FileHandle).GetMethod("CreateNormalizedFileHandle", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [RootPath.Content, path])!;

    /// <summary>Paths are written relative to the mod's folder.</summary>
    private static object MountPath(string project)
    {
        Type type = typeof(ContentBlobData).Assembly.GetType("Keen.VRage.Library.Filesystem.ContentCache.ProjectMountWrapper", throwOnError: true)!;
        object wrapper = Activator.CreateInstance(type, nonPublic: true)!;
        type.GetProperty("ProjectMountPath")!.SetValue(wrapper, project);
        return wrapper;
    }
}
