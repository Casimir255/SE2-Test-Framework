namespace SE2.TestFramework.Inspect;

/// <summary>A game method as the plugin's file names it.</summary>
internal sealed record Target(string Type, string? Assembly, string Method)
{
    /// <summary>The parameter types, separated by ", ". Null: the plugin doesn't name an overload.</summary>
    public string? Parameters { get; init; }
    /// <summary>The plugin patches every overload.</summary>
    public bool EveryOverload { get; init; }
    /// <summary>The plugin picks the overload while it runs.</summary>
    public bool OverloadUnknown { get; init; }
    /// <summary>For the hidden method behind an iterator or async method.</summary>
    public string Suffix { get; init; } = "";

    public string Text => $"{Type}.{Method}{(OverloadUnknown ? "(?)" : Parameters == null ? "" : $"({Parameters})")}{Suffix}";
}

/// <summary>What is known about a value in the plugin's code, without running it.</summary>
internal abstract record Value
{
    public static readonly Value Unknown = new UnknownValue("");
    public static readonly Value Null = new NullValue();
    public static readonly Value NotSet = new NotSetValue();

    /// <summary>The value where two ways through the code meet.</summary>
    public static Value Merge(Value a, Value b) =>
        a.Equals(b) || b is NotSetValue ? a
        : a is NotSetValue ? b
        : a is ArrayValue x && b is ArrayValue y && x.Id == y.Id && x.Items.Length == y.Items.Length
            ? new ArrayValue(x.Id, x.Items.Zip(y.Items, Merge).ToArray())
        : Unknown;
}

/// <summary><paramref name="Why"/> is where it comes from, or empty.</summary>
internal sealed record UnknownValue(string Why) : Value;
internal sealed record NullValue : Value;
/// <summary>The compiler's own caches, empty at first. Whatever is stored next is the value.</summary>
internal sealed record NotSetValue : Value;
internal sealed record TextValue(string Text) : Value;
internal sealed record NumberValue(int Number) : Value;
internal sealed record TypeValue(string Name, string? Assembly) : Value;
internal sealed record AssemblyValue(string? Name) : Value;
internal sealed record PropertyValue(TypeValue Type, string Name) : Value;
/// <summary>A MethodInfo or a delegate of a method.</summary>
internal sealed record MethodValue(Target Target) : Value;
internal sealed record HarmonyValue(string? Id) : Value;
internal sealed record ProcessorValue(Value Target, string? Owner) : Value;
/// <summary><paramref name="Id"/> tells objects apart: the instruction that made it. Priority -1: not set.</summary>
internal sealed record PatchMethodValue(int Id, Value Method, int Priority) : Value;

internal sealed record ArrayValue(int Id, Value[] Items) : Value
{
    public bool Equals(ArrayValue? other) => other != null && Id == other.Id && Items.AsSpan().SequenceEqual(other.Items);
    public override int GetHashCode() => HashCode.Combine(Id, Items.Length);
}
