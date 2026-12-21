using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace SE2.TestFramework.Agent;

/// <summary>
/// Block settings without any game types: which properties count, and turning what a caller sent into
/// a property's type. Problems are FormatExceptions that name what is allowed.
/// </summary>
internal static class SettingValues
{
    /// <summary>The game's FixedPoint is a long of millionths, and its decimal conversion throws past this.</summary>
    public const decimal FixedPointLimit = 9_223_372_036_854m;

    private static readonly Dictionary<Type, string> SimpleNames = new()
    {
        [typeof(bool)] = "bool", [typeof(string)] = "string",
        [typeof(byte)] = "byte", [typeof(sbyte)] = "sbyte", [typeof(short)] = "short", [typeof(ushort)] = "ushort",
        [typeof(int)] = "int", [typeof(uint)] = "uint", [typeof(long)] = "long", [typeof(ulong)] = "ulong",
        [typeof(float)] = "float", [typeof(double)] = "double", [typeof(decimal)] = "decimal",
    };

    public static bool IsSimple(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type.IsEnum || SimpleNames.ContainsKey(type);
    }

    public static string TypeName(Type type) =>
        Nullable.GetUnderlyingType(type) is { } inner ? TypeName(inner) + "?" : SimpleNames.GetValueOrDefault(type, type.Name);

    public static List<string>? AllowedNames(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type.IsEnum ? [.. Enum.GetNames(type)] : null;
    }

    /// <summary>
    /// Public instance properties with a public getter and any setter, whose type passes
    /// <paramref name="accept"/>. Get-only properties are left out: they are computed, and some assert.
    /// Walks up from the most derived type because reflection hides a base class's private setters.
    /// </summary>
    public static List<PropertyInfo> Settable(Type component, Func<Type, bool> accept)
    {
        var found = new List<PropertyInfo>();
        for (Type? t = component; t != null && t != typeof(object); t = t.BaseType)
            foreach (PropertyInfo p in t.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
                if (p.SetMethod != null && p.GetMethod is { IsPublic: true } && p.GetIndexParameters().Length == 0
                    && accept(p.PropertyType) && found.All(f => f.Name != p.Name))
                    found.Add(p);
        return found;
    }

    public static bool IsWritable(PropertyInfo p) =>
        p.SetMethod is { IsPublic: true } set && !set.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(IsExternalInit));

    /// <summary>Finds "Component.Property", or a bare "Property" that only one component has (case-insensitive).</summary>
    public static string ResolveName(IReadOnlyCollection<string> writable, string wanted)
    {
        if (writable.FirstOrDefault(n => n.Equals(wanted, StringComparison.OrdinalIgnoreCase)) is { } exact)
            return exact;
        var matches = writable.Where(n => n[(n.LastIndexOf('.') + 1)..].Equals(wanted, StringComparison.OrdinalIgnoreCase)).ToList();
        return matches.Count switch
        {
            1 => matches[0],
            0 => throw new FormatException($"This block has no such writable setting. Writable: {(writable.Count > 0 ? string.Join(", ", writable) : "none")}."),
            _ => throw new FormatException($"Several components have it. Use one of: {string.Join(", ", matches)}."),
        };
    }

    /// <summary>Converts a JSON value (or null) to a simple type. Text is accepted for every type.</summary>
    public static object? Convert(JsonElement? value, Type target)
    {
        Type? inner = Nullable.GetUnderlyingType(target);
        string? text = value?.ValueKind switch
        {
            null or JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonValueKind.String => value.Value.GetString(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Number => value.Value.GetRawText(),
            _ => throw new FormatException($"Expected {Expected(target)}, not a JSON {value.Value.ValueKind.ToString().ToLowerInvariant()}."),
        };
        if (inner != null && (text == null || text.Trim().Equals("null", StringComparison.OrdinalIgnoreCase)))
            return null;
        if (text == null)
            throw new FormatException($"Expected {Expected(target)}, not null.");
        Type type = inner ?? target;
        if (type == typeof(string))
            return text;
        return FromText(text.Trim(), type) ?? throw new FormatException($"'{text}' is not valid. Expected {Expected(target)}.");
    }

    /// <summary>For the game's FixedPoint: a decimal inside its range.</summary>
    public static decimal ConvertFixedPoint(JsonElement? value)
    {
        var d = (decimal)Convert(value, typeof(decimal))!;
        return Math.Abs(d) <= FixedPointLimit ? d
            : throw new FormatException(FormattableString.Invariant($"'{d}' is out of range (-{FixedPointLimit}..{FixedPointLimit})."));
    }

    /// <summary>What goes over the wire: bool, number or string. JSON has no NaN or infinity, so those become text.</summary>
    public static object? ToWire(object? value) => value switch
    {
        Enum e => e.ToString(),
        float f when !float.IsFinite(f) => f.ToString(CultureInfo.InvariantCulture),
        double d when !double.IsFinite(d) => d.ToString(CultureInfo.InvariantCulture),
        _ => value,
    };

    private static object? FromText(string text, Type type)
    {
        if (type == typeof(bool))
            return text.ToLowerInvariant() switch { "true" or "on" => true, "false" or "off" => false, _ => (object?)null };
        if (type.IsEnum)
            return EnumFromText(text, type);

        var ci = CultureInfo.InvariantCulture;
        const NumberStyles style = NumberStyles.Float; // no thousands separators: "1,5" must not become 15
        if (type == typeof(float))
            return float.TryParse(text, style, ci, out float f) && float.IsFinite(f) ? f : null;
        if (type == typeof(double))
            return double.TryParse(text, style, ci, out double d) && double.IsFinite(d) ? d : null;
        if (!decimal.TryParse(text, style, ci, out decimal m))
            return null;
        if (type == typeof(decimal))
            return m;
        if (m != decimal.Truncate(m))
            return null;
        try { return System.Convert.ChangeType(m, type, ci); }
        catch (OverflowException) { return null; }
    }

    /// <summary>By name only: a number could silently pick the wrong member. [Flags] enums take "A, B".</summary>
    private static object? EnumFromText(string text, Type type)
    {
        string[] parts = type.IsDefined(typeof(FlagsAttribute), false) ? text.Split(',', StringSplitOptions.TrimEntries) : [text];
        string[] names = Enum.GetNames(type);
        return parts.All(p => names.Contains(p, StringComparer.OrdinalIgnoreCase))
            ? Enum.Parse(type, string.Join(',', parts), ignoreCase: true)
            : null;
    }

    private static string Expected(Type target)
    {
        Type type = Nullable.GetUnderlyingType(target) ?? target;
        string what = type == typeof(bool) ? "true or false"
            : type.IsEnum ? $"one of: {string.Join(", ", Enum.GetNames(type))}"
            : type == typeof(string) ? "text"
            : type == typeof(float) || type == typeof(double) || type == typeof(decimal) ? "a number"
            : $"a whole number {type.GetField("MinValue")!.GetValue(null)}..{type.GetField("MaxValue")!.GetValue(null)}";
        return type == target ? what : what + ", or null";
    }
}
