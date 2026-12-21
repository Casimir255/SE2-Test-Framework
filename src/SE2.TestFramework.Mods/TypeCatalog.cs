using System.Reflection.PortableExecutable;
using System.Text.Json.Serialization;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace SE2.TestFramework.Mods;

/// <summary>A type as a definition file can use it.</summary>
internal sealed class TypeEntry
{
    public string Bundle { get; set; } = "";
    /// <summary>The base type, in the notation of <see cref="TypeName"/>.</summary>
    public string? Base { get; set; }
    /// <summary>The property names the type's generated JSON reader accepts, with their types. Null: not known, so nothing is checked.</summary>
    public Dictionary<string, string>? Properties { get; set; }
    /// <summary>Names of removed and renamed properties, which the game still reads from older files.</summary>
    public HashSet<string>? OldProperties { get; set; }
    /// <summary>The game converts older files with code of its own, so they may hold anything.</summary>
    public bool Converts { get; set; }
    public List<string>? EnumNames { get; set; }
    /// <summary>For a definition: the type its files are written as.</summary>
    public string? ObjectBuilder { get; set; }
}

/// <summary>A type with its generic arguments, written as Name{Arg,Arg}. An array is "[]{Element}".</summary>
internal sealed record TypeName(string Name, List<TypeName> Args)
{
    public static readonly TypeName Unknown = new("?", []);

    public static TypeName Parse(string text)
    {
        int at = 0;
        return Parse(text, ref at);
    }

    private static TypeName Parse(string text, ref int at)
    {
        int start = at;
        while (at < text.Length && text[at] is not ('{' or '}' or ','))
            at++;
        var result = new TypeName(text[start..at], []);
        if (at < text.Length && text[at] == '{')
            do
            {
                at++;
                result.Args.Add(Parse(text, ref at));
            } while (text[at] == ',');
        else
            return result;
        at++;
        return result;
    }

    /// <summary>Puts the arguments of the type that declares this one in place of its generic parameters (!0, !1).</summary>
    public TypeName With(List<TypeName> args)
    {
        if (Name.StartsWith('!'))
            return int.TryParse(Name.AsSpan(1), out int i) && i < args.Count ? args[i] : Unknown;
        return Args.Count == 0 ? this : new(Name, Args.ConvertAll(a => a.With(args)));
    }

    public static string From(TypeReference type) => type switch
    {
        GenericParameter p => p.Type == GenericParameterType.Type ? "!" + p.Position : "?",
        ArrayType a => "[]{" + From(a.ElementType) + "}",
        GenericInstanceType g => NameOf(g.ElementType) + "{" + string.Join(',', g.GenericArguments.Select(From)) + "}",
        IModifierType m => From(m.ElementType),
        ByReferenceType r => From(r.ElementType),
        _ => NameOf(type),
    };

    public static string NameOf(TypeReference type) => type.FullName.Replace('/', '+');
}

/// <summary>
/// The types in the game's (or a mod's) DLLs that definition files can name. Every serializable type has a generated
/// "Serializer" with a method that compares each property name of the file with the names it knows; those strings are
/// the exact list of allowed names, so nothing has to be guessed from fields and attributes.
/// </summary>
internal sealed class TypeCatalog
{
    public Dictionary<string, string> Bundles { get; set; } = [];
    public Dictionary<string, TypeEntry> Types { get; set; } = [];
    /// <summary>Earlier names of types, which the game still accepts.</summary>
    public Dictionary<string, string> OldNames { get; set; } = [];

    /// <summary>DLLs that could not be read, with the reason. Their types are missing here.</summary>
    [JsonIgnore]
    public Dictionary<string, string> Unreadable { get; } = [];

    private Dictionary<string, string>? _definitionOf;

    public TypeEntry? Find(string name) => Types.GetValueOrDefault(name);

    /// <summary>The current name for a name in a file, or null if there is no such type.</summary>
    public string? Resolve(string name)
    {
        if (Types.ContainsKey(name))
            return name;
        if (OldNames.TryGetValue(name, out string? now))
            return now;
        // A nested type of a type that was renamed, or one that was renamed itself.
        int plus = name.LastIndexOf('+');
        return plus > 0 && Resolve(name[..plus]) is { } outer
            && (Types.ContainsKey(outer + name[plus..]) ? outer + name[plus..] : OldNames.GetValueOrDefault(outer + name[plus..])) is { } nested ? nested : null;
    }

    public bool IsA(string? type, string wanted)
    {
        for (; type != null; type = Find(type)?.Base is { } b ? TypeName.Parse(b).Name : null)
            if (type == wanted)
                return true;
        return false;
    }

    /// <summary>Like <see cref="IsA"/>, but null if one of the base types is not known.</summary>
    public bool? MayBeA(string type, string wanted)
    {
        if (IsA(type, wanted))
            return true;
        for (string? t = type; t != null && !t.StartsWith("System.", StringComparison.Ordinal);)
        {
            if (Find(t) is not { } entry)
                return null;
            t = entry.Base == null ? null : TypeName.Parse(entry.Base).Name;
        }
        return false;
    }

    /// <summary>The definition type a file with this $Type becomes.</summary>
    public string? DefinitionOf(string objectBuilder)
    {
        if (_definitionOf == null)
        {
            var map = new Dictionary<string, string>();
            foreach (var (name, entry) in Types)
                if (entry.ObjectBuilder != null)
                    map.TryAdd(entry.ObjectBuilder, name);
            _definitionOf = map;
        }
        return _definitionOf.GetValueOrDefault(objectBuilder);
    }

    /// <summary>This catalog plus a mod's own types.</summary>
    public TypeCatalog With(TypeCatalog other)
    {
        var all = new TypeCatalog { Bundles = new(Bundles), Types = new(Types), OldNames = new(OldNames) };
        foreach (var (k, v) in other.Bundles) all.Bundles.TryAdd(k, v);
        foreach (var (k, v) in other.Types) all.Types.TryAdd(k, v);
        foreach (var (k, v) in other.OldNames) all.OldNames.TryAdd(k, v);
        foreach (var (k, v) in Unreadable.Concat(other.Unreadable)) all.Unreadable.TryAdd(k, v);
        return all;
    }

    /// <summary>Reads the DLLs as files. DLLs that aren't .NET, or (for the game) that no bundle names, are skipped.
    /// Damaged ones are listed in <see cref="Unreadable"/>.</summary>
    /// <param name="references">The folder with the DLLs these refer to.</param>
    public static TypeCatalog Read(IEnumerable<string> dlls, string references, bool bundledOnly)
    {
        var catalog = new TypeCatalog();
        var parts = dlls.AsParallel().AsOrdered().Select(dll =>
        {
            var part = new TypeCatalog();
            try
            {
                byte[] file = File.ReadAllBytes(dll);
                using (var pe = new PEReader(new MemoryStream(file)))
                    if (!pe.HasMetadata)
                        return part; // native code
                // Cecil has to look up an enum's size to read an attribute that has one.
                using var resolver = new DefaultAssemblyResolver();
                resolver.AddSearchDirectory(references);
                resolver.AddSearchDirectory(Path.GetDirectoryName(dll));
                using var module = ModuleDefinition.ReadModule(new MemoryStream(file), new ReaderParameters(ReadingMode.Deferred) { AssemblyResolver = resolver });
                part.Add(module, bundledOnly);
            }
            catch (Exception ex) // Cecil throws almost anything for a damaged file.
            {
                return new TypeCatalog { Unreadable = { [dll] = ex.Message } };
            }
            return part;
        });
        foreach (TypeCatalog part in parts)
            catalog = catalog.Merge(part);
        return catalog;
    }

    private TypeCatalog Merge(TypeCatalog part)
    {
        foreach (var (k, v) in part.Bundles) Bundles[k] = v;
        foreach (var (k, v) in part.Types) Types.TryAdd(k, v);
        foreach (var (k, v) in part.OldNames) OldNames.TryAdd(k, v);
        foreach (var (k, v) in part.Unreadable) Unreadable.TryAdd(k, v);
        return this;
    }

    private void Add(ModuleDefinition module, bool bundledOnly)
    {
        var bundle = module.Assembly?.CustomAttributes.FirstOrDefault(a => a.AttributeType.Name == "BundleAttribute");
        if (bundle == null && bundledOnly)
            return;
        string name = bundle?.ConstructorArguments[0].Value as string ?? "@" + module.Assembly?.Name.Name;
        Bundles[name] = bundle?.ConstructorArguments[1].Value as string ?? module.Assembly?.Name.Version.ToString() ?? "0.0.0.0";
        foreach (TypeDefinition type in module.GetTypes())
            if (!type.Name.StartsWith('<') && type.Name is not ("Serializer" or "Cloner" or "TypeInfoHolder") && !type.Name.EndsWith("_Migrations"))
                Add(type, name);
    }

    private void Add(TypeDefinition type, string bundle)
    {
        string name = TypeName.NameOf(type);
        var entry = new TypeEntry { Bundle = bundle, Base = type.BaseType == null ? null : TypeName.From(type.BaseType) };
        if (type.IsEnum)
            entry.EnumNames = [.. type.Fields.Where(f => f.IsStatic).Select(f => f.Name)];
        if (type.Interfaces.Select(i => i.InterfaceType).OfType<GenericInstanceType>().FirstOrDefault(i => i.ElementType.Name == "IObjectBuilderInitializable`1") is { } init)
            entry.ObjectBuilder = TypeName.NameOf(init.GenericArguments[0]);
        try
        {
            AddProperties(type, entry);
            AddOldNames(type, name);
        }
        catch (AssemblyResolutionException)
        {
            entry.Properties = null; // The type exists, but what it holds isn't known.
        }
        Types.TryAdd(name, entry);
    }

    private static void AddProperties(TypeDefinition type, TypeEntry entry)
    {
        MethodDefinition? reader = type.NestedTypes.FirstOrDefault(t => t.Name == "Serializer")?.Methods
            .FirstOrDefault(m => m.Name == "TryDeserializeMember" && m.HasBody && m.Parameters.Any(p => p.ParameterType.FullName == "System.String"));
        if (reader == null)
            return;

        var members = new Dictionary<string, TypeReference>();
        foreach (IMemberDefinition m in type.Properties.Cast<IMemberDefinition>().Concat(type.Fields))
        {
            var marks = m.CustomAttributes;
            foreach (var mark in marks.Where(a => a.AttributeType.Name.Contains("Migration")))
            {
                (entry.OldProperties ??= []).Add(m.Name);
                foreach (var arg in mark.ConstructorArguments)
                    if (arg.Value is string text)
                        entry.OldProperties.Add(text);
            }
            string serialized = marks.FirstOrDefault(a => a.AttributeType.Name == "SerializeAttribute")?.Fields
                .FirstOrDefault(f => f.Name == "Name").Argument.Value as string ?? m.Name;
            members.TryAdd(serialized, m is PropertyDefinition p ? p.PropertyType : ((FieldDefinition)m).FieldType);
        }
        entry.Converts = type.Methods.Any(m => m.CustomAttributes.Any(a => a.AttributeType.Name == "MigrationAttribute"));
        var properties = new Dictionary<string, string>();
        foreach (Instruction i in reader.Body.Instructions)
            if (i.OpCode == OpCodes.Ldstr)
            {
                string property = (string)i.Operand;
                properties[property] = members.TryGetValue(property, out TypeReference? t) ? TypeName.From(t) : "?";
            }
        // A struct that reads nothing by name (ColorLinear) is read some other way.
        if (properties.Count > 0 || !type.IsValueType)
            entry.Properties = properties;
    }

    private void AddOldNames(TypeDefinition type, string name)
    {
        string prefix = type.DeclaringType != null ? TypeName.NameOf(type.DeclaringType) + "+" : type.Namespace + ".";
        string arity = type.HasGenericParameters ? "`" + type.GenericParameters.Count : "";
        foreach (var mark in type.CustomAttributes)
        {
            if (mark.AttributeType.Name != "NameMigrationAttribute")
                continue;
            foreach (var arg in mark.ConstructorArguments.Skip(1))
                if (arg.Value is string old)
                {
                    string full = (old.Contains('.') && type.DeclaringType == null ? old : prefix + old) + arity;
                    if (full != name)
                        OldNames.TryAdd(full, name);
                }
        }
    }
}
