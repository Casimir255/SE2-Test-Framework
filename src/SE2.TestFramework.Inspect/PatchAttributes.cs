using System.Text;
using Mono.Cecil;

namespace SE2.TestFramework.Inspect;

/// <summary>
/// The Harmony attributes of a class or method, merged the way Harmony does it: later ones win. Decoded by hand,
/// because Cecil wants to open 0Harmony.dll to know how big its enums are.
/// </summary>
internal sealed class PatchAttributes
{
    private const string Prefix = "HarmonyLib.Harmony";

    // HarmonyLib.MethodType. Those after Async came with Harmony 2.4.
    private const int Normal = 0, Getter = 1, Setter = 2, Constructor = 3, StaticConstructor = 4, Enumerator = 5, Async = 6,
        Finalizer = 7, EventAdd = 8, EventRemove = 9, FirstOperator = 10;
    private static readonly string[] Operators =
    [
        "Implicit", "Explicit", "UnaryPlus", "UnaryNegation", "LogicalNot", "OnesComplement", "Increment", "Decrement", "True", "False",
        "Addition", "Subtraction", "Multiply", "Division", "Modulus", "BitwiseAnd", "BitwiseOr", "ExclusiveOr", "LeftShift", "RightShift",
        "Equality", "Inequality", "GreaterThan", "LessThan", "GreaterThanOrEqual", "LessThanOrEqual", "Comma",
    ];

    private readonly HashSet<string> _names = new();
    private TypeValue? _type;
    private string? _method;
    private int? _kind;
    private string? _parameters;

    /// <summary>-1: not set.</summary>
    public int Priority { get; private set; } = -1;
    /// <summary>An attribute derived from Harmony's. What it sets isn't known.</summary>
    public string? Custom { get; private set; }
    public bool Any => _names.Count > 0;

    /// <summary>Whether [Harmony<paramref name="name"/>] is there.</summary>
    public bool Has(string name) => _names.Contains(Prefix + name);

    public static PatchAttributes Of(IEnumerable<ICustomAttributeProvider> from)
    {
        var all = new PatchAttributes();
        foreach (CustomAttribute attribute in from.Where(p => p.HasCustomAttributes).SelectMany(p => p.CustomAttributes))
            all.Add(attribute);
        return all;
    }

    /// <summary>These, with those of a method on top.</summary>
    public PatchAttributes With(PatchAttributes detail) => new()
    {
        _type = detail._type ?? _type,
        _method = detail._method ?? _method,
        _kind = detail._kind ?? _kind,
        _parameters = detail._parameters ?? _parameters,
        Priority = Math.Max(Priority, detail.Priority),
        Custom = detail.Custom ?? Custom,
    };

    private void Add(CustomAttribute attribute)
    {
        string name = attribute.AttributeType.FullName;
        if (attribute.AttributeType is TypeDefinition { BaseType.Namespace: "HarmonyLib" })
        {
            Custom = name;
            _names.Add(name);
        }
        if (!name.StartsWith(Prefix, StringComparison.Ordinal))
            return;
        _names.Add(name);
        if (name is not (Prefix + "Patch" or Prefix + "Priority"))
            return;

        var parameters = attribute.Constructor.Parameters.Select(p => p.ParameterType).ToList();
        List<object?> values = Decode(attribute.GetBlob(), parameters);
        if (name == Prefix + "Priority")
        {
            Priority = (int)values[0]!;
            return;
        }
        // (string typeName, string methodName, MethodType) is the only one with two names.
        bool named = parameters.Count(p => p.FullName == "System.String") == 2;
        object?[]? types = null, variations = null;
        for (int i = 0; i < values.Count; i++)
        {
            switch (parameters[i].FullName)
            {
                case "System.String" when named && i == 0:
                case "System.Type":
                    _type = values[i] is string type ? TypeOf(type, attribute) : _type;
                    break;
                case "System.String":
                    _method = (string?)values[i] ?? _method;
                    break;
                case "HarmonyLib.MethodType":
                    _kind = (int)values[i]!;
                    break;
                case "System.Type[]":
                    types = (object?[]?)values[i];
                    break;
                case "HarmonyLib.ArgumentType[]":
                    variations = (object?[]?)values[i];
                    break;
            }
        }
        // ArgumentType: Normal, Ref, Out, Pointer.
        if (types != null)
            _parameters = string.Join(", ", types.Select((t, i) => TypeNames.Parse((string?)t ?? "?").Name
                + (variations?.ElementAtOrDefault(i) switch { 1 or 2 => "&", 3 => "*", _ => "" })));
    }

    /// <summary>Attributes name the plugin's own types without an assembly.</summary>
    private static TypeValue TypeOf(string name, CustomAttribute attribute)
    {
        var (type, assembly) = TypeNames.Parse(name);
        ModuleDefinition module = attribute.Constructor.Module;
        return new TypeValue(type, assembly ?? (module.GetType(type.Replace('+', '/')) != null ? module.Assembly.Name.Name : null));
    }

    /// <summary>The method these name, like PatchTools.GetOriginalMethod (Harmony 2.4.3). Null, with the reason, when they don't name one.</summary>
    public Target? Original(out string problem)
    {
        problem = "";
        if (_type is not { } type)
        {
            problem = "The attributes name no class.";
            return null;
        }
        Target Method(string name, string? parameters, string suffix = "") => new(type.Name, type.Assembly, name) { Parameters = parameters, Suffix = suffix };
        int kind = _kind ?? Normal;
        switch (kind)
        {
            case Constructor: return Method(".ctor", _parameters ?? "");
            case StaticConstructor: return Method(".cctor", "");
            case Finalizer: return Method("Finalize", "");
            case >= FirstOperator when kind - FirstOperator < Operators.Length: return Method("op_" + Operators[kind - FirstOperator], _parameters);
            // Without a name these are the indexer.
            case Getter when string.IsNullOrEmpty(_method): return Method("get_Item", _parameters);
            case Setter when string.IsNullOrEmpty(_method): return Method("set_Item", null);
        }
        if (string.IsNullOrEmpty(_method))
        {
            problem = $"The attributes name no method of {type.Name}.";
            return null;
        }
        switch (kind)
        {
            case Normal: return Method(_method, _parameters);
            case Getter: return Method("get_" + _method, "");
            case Setter: return Method("set_" + _method, null);
            case Enumerator or Async: return Method(_method, _parameters, KnownCalls.Behind);
            case EventAdd: return Method("add_" + _method, null);
            case EventRemove: return Method("remove_" + _method, null);
        }
        problem = $"MethodType {kind} of {type.Name}.{_method} is not known here.";
        return null;
    }

    /// <summary>The class these name, for patches of the whole class.</summary>
    public string? TypeName => _type?.Name;

    // ---------------- ECMA-335 II.23.3 ----------------

    private static List<object?> Decode(byte[] blob, List<TypeReference> parameters)
    {
        using var reader = new BinaryReader(new MemoryStream(blob));
        reader.ReadUInt16(); // always 1
        return parameters.Select(p => Read(reader, p)).ToList();
    }

    private static object? Read(BinaryReader reader, TypeReference type)
    {
        if (type is ArrayType array)
        {
            int count = reader.ReadInt32();
            return count < 0 ? null : Enumerable.Range(0, count).Select(_ => Read(reader, array.ElementType)).ToArray();
        }
        // Harmony's enums are all ints.
        return type.FullName is "System.String" or "System.Type" ? Text(reader) : type.FullName == "System.Boolean" ? reader.ReadBoolean() : reader.ReadInt32();
    }

    private static string? Text(BinaryReader reader)
    {
        int first = reader.ReadByte();
        if (first == 0xFF)
            return null;
        int length = (first & 0x80) == 0 ? first
            : (first & 0x40) == 0 ? ((first & 0x3F) << 8) | reader.ReadByte()
            : ((first & 0x1F) << 24) | (reader.ReadByte() << 16) | (reader.ReadByte() << 8) | reader.ReadByte();
        return Encoding.UTF8.GetString(reader.ReadBytes(length));
    }
}
