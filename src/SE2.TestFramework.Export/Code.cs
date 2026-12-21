using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Export;

/// <summary>C# literals. Names in a recording come from the game and from players, so nothing gets into the code unescaped.</summary>
internal static class Code
{
    private static readonly HashSet<string> Keywords = new((
        "abstract as base bool break byte case catch char checked class const continue decimal default delegate do double else enum event explicit extern false finally fixed "
        + "float for foreach goto if implicit in int interface internal is lock long namespace new null object operator out override params private protected public readonly "
        + "ref return sbyte sealed short sizeof stackalloc static string struct switch this throw true try typeof uint ulong unchecked unsafe ushort using virtual void volatile while "
        // Only special in some places, but not good names anywhere.
        + "async await dynamic field file global nameof nint notnull nuint partial record required scoped unmanaged var when where with yield").Split(' '));

    public static bool IsKeyword(string text) => Keywords.Contains(text);

    /// <summary>ASCII only, which is stricter than C#.</summary>
    public static bool IsName(string text) =>
        text.Length > 0 && !char.IsAsciiDigit(text[0]) && text.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    public static string Text(string text)
    {
        var b = new StringBuilder("\"");
        foreach (char c in text)
            b.Append(c switch
            {
                '"' => "\\\"",
                '\\' => @"\\",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ => IsPlain(c) ? c.ToString() : $"\\u{(int)c:X4}",
            });
        return b.Append('"').ToString();
    }

    /// <summary>For a // comment: one line, not too long.</summary>
    public static string Comment(string text, int length = 160)
    {
        var b = new StringBuilder();
        foreach (char c in text.Length > length ? text[..length] + "..." : text)
            b.Append(IsPlain(c) ? c : ' ');
        return b.ToString();
    }

    /// <summary>No line ends, no control characters, and nothing invisible or that changes the reading direction.</summary>
    private static bool IsPlain(char c) => c is >= ' ' and <= '~' || (c > '~' && char.GetUnicodeCategory(c) is not (
        UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned
        or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.SpaceSeparator));

    public static string Number(double n)
    {
        string text = n.ToString("R", CultureInfo.InvariantCulture);
        return text == "-0" ? "0" : text;
    }

    public static string Bool(bool b) => b ? "true" : "false";

    public static string Vector(Vec3 v) => $"new Vec3({Number(v.X)}, {Number(v.Y)}, {Number(v.Z)})";

    public static string Turn(Quat q) => $"new Quat({Number(q.X)}, {Number(q.Y)}, {Number(q.Z)}, {Number(q.W)})";

    public static string Cells(IEnumerable<int> cell) => string.Join(", ", cell.Select(c => c.ToString(CultureInfo.InvariantCulture)));

    /// <summary>The constant with that value, e.g. WaitKinds.Near, or a literal.</summary>
    public static string Constant(Type constants, object value) =>
        constants.GetFields(BindingFlags.Public | BindingFlags.Static).FirstOrDefault(f => f.IsLiteral && value.Equals(f.GetRawConstantValue())) is { } field
            ? $"{constants.Name}.{field.Name}"
            : value is string s ? Text(s) : Convert.ToString(value, CultureInfo.InvariantCulture)!;

    /// <summary>
    /// An object with only the properties that differ from the default. <paramref name="replace"/> may give the code for a
    /// property's value; an empty text leaves the property out.
    /// </summary>
    public static string New(object value, Func<string, object?, string?> replace)
    {
        Type type = value.GetType();
        object blank = Activator.CreateInstance(type)!;
        var parts = new List<string>();
        // The base type first: a block's grid and cell before what to do with it.
        foreach (PropertyInfo p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite).OrderBy(p => p.DeclaringType == type))
        {
            object? v = p.GetValue(value);
            string? code = replace(p.Name, v);
            if (code == null && !Equals(v, p.GetValue(blank)))
                code = v switch
                {
                    null => "null",
                    string s => Text(s),
                    bool b => Bool(b),
                    int or long => Convert.ToString(v, CultureInfo.InvariantCulture)!,
                    double d => Number(d),
                    Vec3 vector => Vector(vector),
                    Quat q => Turn(q),
                    TurnRate t => $"new TurnRate({Number(t.Pitch)}, {Number(t.Yaw)}, {Number(t.Roll)})",
                    IEnumerable<int> cell => $"[{Cells(cell)}]",
                    IEnumerable<string> texts => $"[{string.Join(", ", texts.Select(Text))}]",
                    IEnumerable<object> items => $"[{string.Join(", ", items.Select(x => New(x, replace)))}]",
                    IDictionary => throw new NotSupportedException($"{type.Name}.{p.Name}"),
                    _ => New(v, replace),
                };
            if (!string.IsNullOrEmpty(code))
                parts.Add($"{p.Name} = {code}");
        }
        return parts.Count == 0 ? $"new {type.Name}()" : $"new {type.Name} {{ {string.Join(", ", parts)} }}";
    }

    /// <summary>Any JSON as C# that is sent as the same JSON. <paramref name="replace"/> may give the code for a text.</summary>
    public static string Value(JsonElement json, Func<string, string?> replace)
    {
        switch (json.ValueKind)
        {
            case JsonValueKind.True: return "true";
            case JsonValueKind.False: return "false";
            case JsonValueKind.String: return replace(json.GetString()!) ?? Text(json.GetString()!);
            case JsonValueKind.Number:
                string raw = json.GetRawText();
                if (int.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int i)) return Number(i);
                if (long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long l)) return l == long.MinValue ? "long.MinValue" : l.ToString(CultureInfo.InvariantCulture) + "L";
                // A d, so that 5E+20 and 5.0 are doubles for sure.
                return json.TryGetDouble(out double d) && double.IsFinite(d) ? Number(d) + "d" : $"JsonDocument.Parse({Text(raw)}).RootElement";
            case JsonValueKind.Array:
                List<JsonElement> items = [.. json.EnumerateArray()];
                bool same = items.Count > 0 && items.All(x => x.ValueKind == JsonValueKind.String);
                return $"new {(same ? "string" : "object?")}[] {{ {string.Join(", ", items.Select(x => Value(x, replace)))} }}";
            case JsonValueKind.Object:
                List<JsonProperty> all = [.. json.EnumerateObject()];
                bool anonymous = all.Count > 0 && all.Select(p => p.Name).Distinct().Count() == all.Count
                    // The client writes property names in camel case, and leaves nulls out.
                    && all.All(p => IsName(p.Name) && JsonNamingPolicy.CamelCase.ConvertName(p.Name) == p.Name && p.Value.ValueKind != JsonValueKind.Null);
                return anonymous
                    ? $"new {{ {string.Join(", ", all.Select(p => $"{(IsKeyword(p.Name) ? "@" : "")}{p.Name} = {Value(p.Value, replace)}"))} }}"
                    : Dictionary(all, replace);
            default: return "null";
        }
    }

    /// <summary>A Dictionary&lt;string, object?&gt;: its keys are sent as they are.</summary>
    public static string Dictionary(IEnumerable<JsonProperty> all, Func<string, string?> replace) =>
        $"new Dictionary<string, object?> {{ {string.Join(", ", all.Select(p => $"[{Text(p.Name)}] = {Value(p.Value, replace)}"))} }}";
}
