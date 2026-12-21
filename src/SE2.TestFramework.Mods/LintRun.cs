using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SE2.TestFramework.Mods;

/// <summary>One check of one mod.</summary>
internal sealed class LintRun
{
    private const string Definition = "Keen.VRage.Library.Definitions.Definition";
    private const string PartialDiff = "Keen.VRage.ContentPipeline.Definitions.PartialDefinitionDiff";
    private const string Meta = "Keen.VRage.ContentPipeline.Metafiles.MetaData";

    // The projects of the game itself: Vanilla and Engine. Other dependencies are mods, which aren't looked at.
    private static readonly Guid[] GameProjects = [new("56dacb76-e25e-468a-9432-21964a9a0569"), new("079da0f2-4755-491e-8688-b68b91b2fad3")];

    private static readonly HashSet<string> Collections =
    [
        "[]", "System.Collections.Generic.List`1", "System.Collections.Generic.HashSet`1", "System.Collections.Generic.SortedSet`1",
        "System.Collections.Immutable.ImmutableArray`1", "System.Collections.Generic.Dictionary`2",
        "Keen.VRage.Library.Collections.MergeableList`1", "Keen.VRage.Library.Collections.MergeableBag`1",
        "Keen.VRage.Library.Collections.KeyedList`2", "Keen.VRage.Library.Collections.KeyedBag`2",
    ];

    private readonly ModFolder _mod;
    private readonly GameContent? _game;
    private readonly TypeCatalog? _types;
    private readonly bool _isGameContent;
    private readonly bool _hasOtherDependencies;
    // The mod's definitions with their $Type, and all its files with a GUID.
    private readonly Dictionary<Guid, string> _own = [];
    private readonly Dictionary<Guid, string> _ownAssets = [];
    private readonly HashSet<string> _scriptTypes = [];
    // Set when a file that names types or assets of the mod could not be read.
    private bool _scriptsUnknown;
    private bool _assetsUnknown;

    // The file being checked.
    private ModFolder.Source _file = null!;
    private HashSet<string> _bundles = [];
    private bool _older;
    private bool _inChange;

    public List<ModProblem> Problems { get; } = [];

    public LintRun(ModFolder mod, GameContent? game)
    {
        _mod = mod;
        _game = game;
        _hasOtherDependencies = mod.Dependencies.Except(GameProjects).Any();
        if (game == null)
            return;
        _isGameContent = mod.Folder.StartsWith(game.Folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        _types = mod.Dlls.Count > 0 ? game.Types.With(TypeCatalog.Read(mod.Dlls, Path.Combine(game.Folder, "Game2"), bundledOnly: false)) : game.Types;
    }

    public void Report(ModSeverity severity, string code, string file, int? line, string message) => Problems.Add(new(severity, code, file, line, message));

    private void Error(string code, JsonValue at, string message) => Report(ModSeverity.Error, code, _file.Relative, _file.Json.LineOf(at), message);

    private void Warning(string code, int offset, string message) => Report(ModSeverity.Warning, code, _file.Relative, _file.Json.LineOf(offset), message);

    public void Check()
    {
        CheckGuids();
        CheckBuilt();
        foreach (var (dll, reason) in _types?.Unreadable ?? [])
            Unreadable(dll, reason, "Types from it are not checked.");
        foreach (string script in _mod.Scripts)
            if (TryRead(script, File.ReadAllText, "Types from it are not checked.") is { } code)
                foreach (Match m in Regex.Matches(code, @"\b(?:class|struct|record|enum|interface)\s+(\w+)"))
                    _scriptTypes.Add(m.Groups[1].Value);
            else
                _scriptsUnknown = true;

        foreach (var (asset, (meta, _)) in _mod.Metas)
        {
            _file = meta;
            CheckMeta(asset);
        }
        foreach (ModFolder.Source file in _mod.Files.Where(f => !ModFolder.Has(f.Path, ".loc-texts")))
        {
            _file = file;
            if (ModFolder.Has(file.Path, ".partialdef"))
                CheckPartial();
            else
                CheckDefinition();
        }
    }

    // ---- the mod as a whole ----

    private void Unreadable(string path, string reason, string effect) =>
        Report(ModSeverity.Warning, ModCodes.Unreadable, path.StartsWith(_mod.Folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? _mod.Relative(path) : path,
            null, $"Can't be read, it may be damaged or in use: {reason.TrimEnd('.')}. {effect}");

    /// <summary>What <paramref name="read"/> returns, or null (reported) if the file can't be read.</summary>
    private T? TryRead<T>(string path, Func<string, T> read, string effect) where T : class
    {
        try
        {
            return read(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Unreadable(path, ex.Message, effect);
            return null;
        }
    }

    private void CheckGuids()
    {
        var owners = new Dictionary<Guid, List<(string File, int Line)>>();
        void Own(Guid guid, ModFolder.Source file, JsonValue? at)
        {
            if (!owners.TryGetValue(guid, out var list))
                owners[guid] = list = [];
            list.Add((file.Relative, at == null ? 1 : file.Json.LineOf(at)));
        }

        var definitions = _mod.Definitions.ToDictionary(d => d.File);
        foreach (ModFolder.Source file in _mod.Files)
            if (definitions.TryGetValue(file.Relative, out ModDefinition? d) && d.Guid != Guid.Empty)
            {
                JsonValue? value = file.Json.Root["$Value"];
                Own(d.Guid, file, value?["Guid"] ?? value?["Manipulator"]?["Guid"]);
                _own.TryAdd(d.Guid, d.Type);
            }
        foreach (var (asset, (meta, id)) in _mod.Metas)
            if (id is { } guid && guid != Guid.Empty)
            {
                string relative = _mod.Relative(asset);
                _ownAssets.TryAdd(guid, relative);
                if (!definitions.ContainsKey(relative))
                    Own(guid, meta, meta.Json.Root["$Value"]?["AssetID"]);
            }
        // A mod that comes without Assets has the GUIDs of its textures and models only here.
        string cache = Path.Combine(_mod.Folder, "Content", "contentcache.vrb");
        byte[]? list = File.Exists(cache) ? TryRead(cache, File.ReadAllBytes, "The files it lists are not checked.") : null;
        _assetsUnknown = list == null && File.Exists(cache);
        if (list != null)
        {
            var built = new Dictionary<Guid, string>();
            GameContent.ReadAssets(list, built);
            foreach (var (guid, path) in built)
            {
                _ownAssets.TryAdd(guid, Path.Combine("Content", path));
                if (LeavesFolder(path) || !File.Exists(Path.Combine(_mod.Folder, "Content", path)))
                    Report(ModSeverity.Warning, ModCodes.MissingFile, Path.Combine("Content", "contentcache.vrb"), null, $"The built mod lists {path}, but the file is missing. Build the mod again.");
            }
        }

        foreach (var (guid, files) in owners)
        {
            foreach (var (file, line) in files.Skip(1))
                Report(ModSeverity.Error, ModCodes.DuplicateGuid, file, line, $"GUID {guid} is already used by {files[0].File}. Every file needs its own.");
            if (_game != null && !_isGameContent && _game.Assets.TryGetValue(guid, out string? original))
                Report(ModSeverity.Error, ModCodes.GameGuid, files[0].File, files[0].Line,
                    $"GUID {guid} belongs to the game's {original}. The game keeps only one file per GUID, so this doesn't replace it. Use a new GUID, or change the original with a partial definition (.partialdef).");
        }
    }

    private void CheckBuilt()
    {
        if (_mod.ProjectFile == null || _mod.Definitions.Count == 0)
            return;
        var missing = new[] { "definitionsets.vrb", "contentcache.vrb" }.Where(f => !File.Exists(Path.Combine(_mod.Folder, "Content", f))).ToList();
        if (missing.Count > 0)
            Report(ModSeverity.Warning, ModCodes.NotBuilt, "Content", null, $"{string.Join(" and ", missing)} missing, so the mod isn't built and the game won't load its definitions. Build it in Keen's VRage editor.");
    }

    // ---- files ----

    private void CheckMeta(string asset)
    {
        if (!File.Exists(asset) && !Directory.Exists(asset))
            Report(ModSeverity.Warning, ModCodes.MissingFile, _file.Relative, null, $"The file it describes, {Path.GetFileName(asset)}, doesn't exist.");
        // The rest of its data belongs to the editor.
        if (CheckLayout(Meta) is { } value && (_mod.Metas[asset].Guid ?? Guid.Empty) == Guid.Empty)
            Error(ModCodes.NoGuid, value["AssetID"] ?? value, "No valid AssetID, so nothing can refer to the file.");
    }

    private void CheckDefinition()
    {
        if (CheckLayout(null) is not { } value)
            return;
        JsonValue typeValue = _file.Json.Root["$Type"]!;
        JsonValue? guid = value["Guid"];
        // Built content has definitions without a Guid: partial definitions that change one of the game's.
        if (guid != null || _mod.HasAssets)
        {
            if (!Guid.TryParse(guid?.Text, out Guid id) || id == Guid.Empty)
                Error(ModCodes.NoGuid, guid ?? value, guid == null ? "$Value has no Guid." : $"'{guid.Text}' is not a valid Guid.");
            else if (_mod.Metas.GetValueOrDefault(_file.Path).Guid is { } expected && expected != id)
                Error(ModCodes.MetaGuid, guid!, $"The Guid is {id}, but {Path.GetFileName(_file.Path)}.meta says {expected}. The game refuses the definition.");
        }

        string? type = CheckType(typeValue);
        CheckAnywhere(value);
        if (type == null)
            return;
        if (_types!.IsA(type, Definition + "ObjectBuilder"))
            CheckObject(new TypeName(type, []), value);
        else if (!Unsure(type, Definition + "ObjectBuilder"))
            Error(ModCodes.UnknownType, typeValue, $"{Short(type)} is not a definition{(_types.IsA(type, Definition) ? $". Use {type}ObjectBuilder" : "")}.");
    }

    private void CheckPartial()
    {
        if (CheckLayout(PartialDiff) is not { } value)
            return;
        string? type = null;
        if (value["DefinitionType"] is { Kind: JsonValueKind.String } typeValue)
            type = CheckType(typeValue);
        else
            Error(ModCodes.BadLayout, value["DefinitionType"] ?? value, "A partial definition needs a DefinitionType.");

        JsonValue? basedOn = value["BaseDefinition"];
        if (Guid.TryParse(basedOn?.Text, out Guid guid) && guid != Guid.Empty)
            CheckReference(basedOn!, type, ModCodes.BadBase);
        else
            Error(ModCodes.BadBase, basedOn ?? value, "A partial definition needs a BaseDefinition: the GUID of the definition it changes.");

        if (value["Manipulator"] is not { IsObject: true } changes)
            return;
        CheckAnywhere(changes);
        if (type != null && _types!.Find(type)?.ObjectBuilder is { } builder)
            CheckObject(new TypeName(builder, []), changes);
    }

    /// <summary>The three parts every file has, in the order the game insists on. Returns $Value if the rest can be checked.</summary>
    private JsonValue? CheckLayout(string? expectedType)
    {
        JsonValue root = _file.Json.Root;
        string[] parts = ["$Bundles", "$Type", "$Value"];
        var missing = parts.Where(p => root[p] == null).ToList();
        if (missing.Count > 0)
        {
            Error(ModCodes.BadLayout, root, root.IsObject ? $"{string.Join(" and ", missing)} missing." : "The file must be an object with $Bundles, $Type and $Value.");
            return null;
        }
        if (!root.Members.Take(3).Select(m => m.Name).SequenceEqual(parts))
        {
            Error(ModCodes.BadLayout, root, "The file must start with $Bundles, $Type and $Value, in this order.");
            return null;
        }
        JsonValue type = root["$Type"]!, value = root["$Value"]!;
        if (type.Kind != JsonValueKind.String || !value.IsObject)
        {
            Error(ModCodes.BadLayout, type.Kind != JsonValueKind.String ? type : value, "$Type must be a text and $Value an object.");
            return null;
        }
        ReadBundles(root["$Bundles"]!);
        if (expectedType != null && Plain(type.Text) != expectedType)
        {
            Error(ModCodes.UnknownType, type, $"The $Type of a {Path.GetExtension(_file.Path)} file must be VRage:{expectedType}.");
            return null;
        }
        return value;
    }

    private void ReadBundles(JsonValue bundles)
    {
        _bundles = [];
        _older = false;
        // An older layout is a list of { Name, Version }.
        var list = bundles.IsObject ? bundles.Members.Select(m => (m.Name, m.Value))
            : bundles.Items.Where(i => i.String("Name") != null && i["Version"] != null).Select(i => (Name: i.String("Name")!, Value: i["Version"]!));
        foreach (var (name, value) in list)
        {
            string bundle = CurrentBundle(name);
            _bundles.Add(bundle);
            if (!Version.TryParse(value.Text, out Version? version))
            {
                Error(ModCodes.BadLayout, value, $"'{value.Text}' is not a version, like 4.1.1.97.");
                continue;
            }
            if (_types == null || !Version.TryParse(_types.Bundles.GetValueOrDefault(bundle), out Version? installed))
                continue;
            _older |= version != installed;
            if (version > installed)
                Warning(ModCodes.NewerBundle, value.Offset, $"Saved with {bundle} {version}, but the installed game has {installed}. It may not be able to read the file.");
        }
    }

    // ---- types ----

    // The game's bundle and namespace had another name in early files. The game still reads those.
    private static string CurrentBundle(string name) => name == "SpaceEngineers2" ? "Game2" : name;

    /// <summary>A type name of a file without its bundle.</summary>
    private static string Plain(string type)
    {
        type = type[(type.IndexOf(':') + 1)..];
        return type.StartsWith("Keen.SpaceEngineers2.", StringComparison.Ordinal) ? "Keen.Game2." + type["Keen.SpaceEngineers2.".Length..] : type;
    }

    private static string Short(string type) => type[(type.LastIndexOfAny(['.', '+']) + 1)..];

    /// <summary>Whether <paramref name="type"/> may be a <paramref name="wanted"/> after all, through a base type in a DLL that could not be read.</summary>
    private bool Unsure(string type, string wanted) => _types!.Unreadable.Count > 0 && _types.MayBeA(type, wanted) == null;

    /// <summary>The current name of the type a file names. Null if there is none (reported), or if it can't be known.</summary>
    private string? CheckType(JsonValue at)
    {
        string text = at.Text, name = Plain(text);
        int colon = text.IndexOf(':');
        string bundle = colon < 0 ? "" : CurrentBundle(text[..colon]);
        if (_types == null || bundle == "System.Runtime")
            return null;
        if (colon > 0 && !_bundles.Contains(bundle))
            Error(ModCodes.BundleNotListed, at, $"The type is from the bundle '{bundle}', which $Bundles doesn't list. The game refuses the file.");
        if (name.Contains('[') || name.Contains('<'))
            return null; // The game's own files have no generic types to learn the notation from.
        if (_types.Resolve(name) is { } known)
            return known;
        string last = Short(name);
        if (_scriptTypes.Contains(last) || last.EndsWith("ObjectBuilder") && _scriptTypes.Contains(last[..^"ObjectBuilder".Length]))
            return null; // From the mod's scripts, which the game compiles itself.
        // It may be in what could not be read, which is reported.
        if (_types.Unreadable.Count > 0 && !_types.Bundles.ContainsKey(bundle) || _scriptsUnknown && !name.StartsWith("Keen.", StringComparison.Ordinal))
            return null;
        string? near = _types.Types.Keys.FirstOrDefault(t => Short(t).Equals(last, StringComparison.OrdinalIgnoreCase));
        Error(ModCodes.UnknownType, at, $"Unknown type {name}. "
            + (bundle.Length > 0 && !_types.Bundles.ContainsKey(bundle) ? $"There is no bundle '{bundle}'" : "It isn't in the installed game")
            + (_mod.Dlls.Count + _mod.Scripts.Count > 0 ? " or in the mod's code." : ".") + (near != null ? $" Did you mean {near}?" : ""));
        return null;
    }

    // ---- values ----

    /// <summary>What can be checked without knowing a value's type: nested $Type names and references to files.</summary>
    private void CheckAnywhere(JsonValue value)
    {
        foreach (JsonValue item in value.Items)
            CheckAnywhere(item);
        bool changes = value["$DeltaEncoded"] != null;
        foreach (var (name, _, member) in value.Members)
        {
            // What a file only removes or sorts doesn't have to exist any more.
            if (changes && name is ("Removed" or "RemovedKeys" or "Keys"))
                continue;
            if (name == "$Type" && member.Kind == JsonValueKind.String)
                CheckType(member);
            CheckAnywhere(member);
        }
        if (value.Kind != JsonValueKind.String)
            return;
        if (value.Text.StartsWith("{G}", StringComparison.Ordinal))
            CheckAsset(value);
        else if (value.Text.StartsWith("{FH}", StringComparison.Ordinal))
            CheckPath(value, value.Text["{FH}".Length..].Replace('/', '\\').TrimStart('\\'));
    }

    private string Nowhere => "exists neither in the mod nor in the game" + (_hasOtherDependencies ? ". It may be in another mod this one depends on, which isn't checked." : ".");

    private void CheckAsset(JsonValue value)
    {
        if (!Guid.TryParse(value.Text.AsSpan("{G}".Length), out Guid guid))
            Error(ModCodes.WrongValue, value, $"'{value.Text}' is not a reference to a file: {{G}} must be followed by a GUID.");
        // Only a warning: a few of the game's own files have such references, and it runs.
        else if (guid != Guid.Empty && !_assetsUnknown && _game is { Assets.Count: > 0 } && !_game.Assets.ContainsKey(guid) && !_ownAssets.ContainsKey(guid) && !_own.ContainsKey(guid))
            Warning(ModCodes.UnknownAsset, value.Offset, $"File {guid} {Nowhere}");
    }

    /// <summary>A drive letter or "..". Windows ignores dots and spaces at the end of a name.</summary>
    private static bool LeavesFolder(string path) =>
        path.Contains(':') || Path.IsPathRooted(path) || path.Split('\\', '/').Any(p => p.StartsWith("..", StringComparison.Ordinal) && p.Trim('.', ' ').Length == 0);

    private void CheckPath(JsonValue value, string path)
    {
        if (LeavesFolder(path))
        {
            Error(ModCodes.MissingFile, value, $"'{value.Text}' leads out of the mod. Give the path below Content, without a drive letter or \"..\".");
            return;
        }
        if (_game == null || path.Length == 0)
            return;
        // Paths are below Content, and may start with the name of the project.
        string[] roots = [Path.Combine(_mod.Folder, "Content"), _mod.Root, .. _game.ContentRoots];
        string[] paths = path.IndexOf('\\') is > 0 and var slash ? [path, path[(slash + 1)..]] : [path];
        foreach (string root in roots)
            foreach (string p in paths)
                if (File.Exists(Path.Combine(root, p)))
                {
                    if (RealCase(root, p) is { } real && real != p)
                        Warning(ModCodes.Case, value.Offset, $"The file is called {real}, not {p}. Use the same upper and lower case.");
                    return;
                }
        Report(_hasOtherDependencies ? ModSeverity.Warning : ModSeverity.Error, ModCodes.MissingFile, _file.Relative, _file.Json.LineOf(value), $"File {path} {Nowhere}");
    }

    private static string? RealCase(string root, string path)
    {
        string real = "";
        try
        {
            foreach (string part in path.Split('\\'))
            {
                if (part is "" or "." || Directory.EnumerateFileSystemEntries(Path.Combine(root, real), part).Select(Path.GetFileName).FirstOrDefault() is not { } entry)
                    return null;
                real = Path.Combine(real, entry);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null; // The file is there; only its spelling can't be compared.
        }
        return real;
    }

    /// <summary>A reference to a definition. <paramref name="wanted"/> is the type it must have, if known.</summary>
    private void CheckReference(JsonValue value, string? wanted, string unknownCode)
    {
        if (_game == null || !Guid.TryParse(value.Text, out Guid guid) || guid == Guid.Empty)
            return;
        if ((_own.GetValueOrDefault(guid) ?? _game.Definitions.GetValueOrDefault(guid)) is not { } type)
        {
            if (_ownAssets.ContainsKey(guid))
                return;
            if (_game.Assets.TryGetValue(guid, out string? file))
                Error(unknownCode, value, $"{guid} is not a definition but the file {file}.");
            else
                // A change in a list may be left over from an entry its base no longer has. The game has a few of these, and runs.
                Report(_hasOtherDependencies || _inChange ? ModSeverity.Warning : ModSeverity.Error, unknownCode, _file.Relative, _file.Json.LineOf(value), $"Definition {guid} {Nowhere}");
            return;
        }
        if (wanted != null && _types!.Resolve(type) is { } builder && _types.DefinitionOf(builder) is { } actual && !_types.IsA(actual, wanted) && !Unsure(actual, wanted))
            Error(ModCodes.WrongDefinitionType, value, $"Definition {guid} is a {Short(actual)}, but this needs a {Short(wanted)}.");
    }

    private void CheckObject(TypeName type, JsonValue value)
    {
        // The object may name a type derived from the property's.
        if (value.String("$Type") is { } named)
        {
            if (_types!.Resolve(Plain(named)) is not { } actual)
                return; // Already reported.
            if (actual != type.Name)
                type = new TypeName(actual, []);
        }
        if (value["$Value"] is { } inner)
        {
            CheckValue(type, inner, "$Value");
            return;
        }

        var known = new Dictionary<string, TypeName>();
        var old = new HashSet<string>();
        bool complete = true, converts = false;
        for (TypeName? t = type; t != null && t.Name is not ("System.Object" or "System.ValueType");)
        {
            TypeEntry? entry = _types!.Find(t.Name);
            if (entry?.Properties == null)
            {
                complete = false;
                break;
            }
            foreach (var (name, propertyType) in entry.Properties)
                known.TryAdd(name, TypeName.Parse(propertyType).With(t.Args));
            old.UnionWith(entry.OldProperties ?? []);
            converts |= entry.Converts;
            t = entry.Base == null ? null : TypeName.Parse(entry.Base).With(t.Args);
        }

        foreach (var (name, offset, member) in value.Members)
        {
            if (name.StartsWith('$'))
                continue;
            // In an older file, a property that changed may still have its old type.
            bool mayBeOld = _older && (converts || old.Contains(name));
            if (known.TryGetValue(name, out TypeName? propertyType))
            {
                if (!mayBeOld)
                    CheckValue(propertyType, member, name);
            }
            else if (complete && !mayBeOld)
            {
                string? right = known.Keys.FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase));
                Report(ModSeverity.Error, ModCodes.UnknownProperty, _file.Relative, _file.Json.LineOf(offset), $"{Short(type.Name)} has no property '{name}'.{(right != null ? $" Did you mean {right}?" : "")}");
            }
        }
    }

    private void CheckValue(TypeName type, JsonValue value, string name)
    {
        if (value.Kind == JsonValueKind.Null || type.Name.StartsWith('?') || type.Name.StartsWith('!'))
            return;
        bool number = value.Kind == JsonValueKind.Number, text = value.Kind == JsonValueKind.String;
        string? Whole(Int128 min, Int128 max) => number && Int128.TryParse(value.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out Int128 n)
            && n >= min && n <= max && !(min == 0 && value.Text.StartsWith('-')) ? null : $"a whole number from {min} to {max}";
        string? expected = type.Name switch
        {
            "System.Boolean" => value.Kind is JsonValueKind.True or JsonValueKind.False ? null : "true or false",
            "System.String" => text ? null : "a text in quotes",
            "System.Guid" => text && Guid.TryParse(value.Text, out _) ? null : "a GUID",
            "System.Single" or "System.Double" => number || value.Text is "Infinity" or "-Infinity" or "NaN" ? null : "a number",
            // The game reads these with Utf8JsonReader.GetByte and so on, which throw for a fraction and outside the type's range.
            "System.SByte" => Whole(sbyte.MinValue, sbyte.MaxValue),
            "System.Int16" => Whole(short.MinValue, short.MaxValue),
            "System.Int32" => Whole(int.MinValue, int.MaxValue),
            "System.Int64" => Whole(long.MinValue, long.MaxValue),
            "System.Byte" => Whole(0, byte.MaxValue),
            "System.UInt16" => Whole(0, ushort.MaxValue),
            "System.UInt32" => Whole(0, uint.MaxValue),
            "System.UInt64" => Whole(0, ulong.MaxValue),
            _ => null,
        };
        if (expected != null)
            Error(ModCodes.WrongValue, value, $"{name} must be {expected}, not {Describe(value)}.");
        if (type.Name == "System.Nullable`1")
            CheckValue(type.Args[0], value, name);
        else if (Collections.Contains(type.Name))
            CheckCollection(type, value, name);
        else if (_types!.Find(type.Name) is { EnumNames: { } names })
            CheckEnum(type, names, value, name);
        else if (_types.IsA(type.Name, Definition))
        {
            // An object here would be a definition inside a definition; none of the game's files have one.
            if (text && !Guid.TryParse(value.Text, out _))
                Error(ModCodes.WrongValue, value, $"{name} must be the GUID of a definition, not {Describe(value)}.");
            else if (text)
                CheckReference(value, type.Name, ModCodes.UnknownDefinition);
        }
        else if (value.IsObject)
            CheckObject(type, value);
    }

    private void CheckEnum(TypeName type, List<string> names, JsonValue value, string name)
    {
        string all = string.Join(", ", names.Take(12)) + (names.Count > 12 ? "..." : "");
        if (value.Kind is not (JsonValueKind.String or JsonValueKind.Number))
            Error(ModCodes.WrongValue, value, $"{name} must be one of {all}, not {Describe(value)}.");
        else if (value.Kind == JsonValueKind.String && value.Text.Split(',', StringSplitOptions.TrimEntries).FirstOrDefault(n => !names.Contains(n)) is { } unknown)
            Error(ModCodes.WrongValue, value, $"{name}: {Short(type.Name)} has no value '{unknown}'. It has {all}.");
    }

    private void CheckCollection(TypeName type, JsonValue value, string name)
    {
        TypeName element = type.Args[^1];
        TypeName? key = type.Args.Count == 2 ? type.Args[0] : null;
        bool pairs = key != null || type.Name.Contains("Mergeable");

        void Item(JsonValue item)
        {
            if (!pairs)
            {
                CheckValue(element, item, name);
                return;
            }
            // Dictionaries are lists of { $Key, $Value }, the game's keyed lists of { Key, Value }.
            string mark = item["$Key"] != null ? "$" : "";
            if (key != null && _types!.IsA(key.Name, Definition) && item[mark + "Key"] is { Kind: JsonValueKind.String } k)
                CheckValue(key, k, name);
            if (item[mark + "Key"] != null && item[mark + "Value"] is { } v)
                CheckValue(element, v, name);
        }

        if (value.Kind == JsonValueKind.Array)
            value.Items.ForEach(Item);
        else if (value["$DeltaEncoded"] != null)
        {
            // Only what changes against the default or the base definition.
            value["Added"]?.Items.ForEach(Item);
            value["ModifiedKeys"]?.Items.ForEach(Item);
            bool before = _inChange;
            foreach (JsonValue change in value["Changed"]?.Items ?? [])
                if (change["Value"] is { } changed)
                {
                    _inChange = before || change.String("Kind") == "Update";
                    CheckValue(element, changed, name);
                }
            _inChange = before;
        }
        else if (!value.IsObject)
            Error(ModCodes.WrongValue, value, $"{name} must be a list, not {Describe(value)}.");
    }

    private static string Describe(JsonValue value) => value.Kind switch
    {
        JsonValueKind.String => $"\"{(value.Text.Length > 40 ? value.Text[..40] + "..." : value.Text)}\"",
        JsonValueKind.Number => value.Text,
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Array => "a list",
        _ => "an object",
    };
}
