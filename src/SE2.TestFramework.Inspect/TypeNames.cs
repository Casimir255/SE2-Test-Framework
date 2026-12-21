using Mono.Cecil;
using TypeName = System.Reflection.Metadata.TypeName;

namespace SE2.TestFramework.Inspect;

/// <summary>Type names as the running game's list writes them: Type.FullName, without the assemblies of generic arguments.</summary>
internal static class TypeNames
{
    /// <summary>With <paramref name="generic"/> the parameters of that generic type are replaced by its arguments.</summary>
    public static string Of(TypeReference t, GenericInstanceType? generic = null) => t switch
    {
        ArrayType a => $"{Of(a.ElementType, generic)}[{new string(',', a.Rank - 1)}]",
        ByReferenceType r => Of(r.ElementType, generic) + "&",
        PointerType p => Of(p.ElementType, generic) + "*",
        GenericInstanceType g => $"{Of(g.ElementType)}[{string.Join(", ", g.GenericArguments.Select(a => Of(a, generic)))}]",
        IModifierType m => Of(m.ElementType, generic),
        GenericParameter { Type: GenericParameterType.Type } p when generic != null => Of(generic.GenericArguments[p.Position]),
        GenericParameter p => p.Name,
        _ => t.FullName.Replace('/', '+'),
    };

    /// <summary>Null for the .NET libraries: the same type goes by several assembly names there.</summary>
    public static string? AssemblyOf(TypeReference t) => t.GetElementType().Scope switch
    {
        AssemblyNameReference a => Known(a.Name),
        ModuleDefinition m => m.Assembly?.Name.Name,
        _ => null,
    };

    /// <summary>A name as Type.GetType and attributes take it, with or without an assembly.</summary>
    public static (string Name, string? Assembly) Parse(string text)
    {
        if (!TypeName.TryParse(text, out TypeName? t))
            return (text, null);
        TypeName element = t;
        while (element.IsArray || element.IsByRef || element.IsPointer)
            element = element.GetElementType();
        return (Of(t), element.AssemblyName is { } a ? Known(a.Name) : null);
    }

    private static string Of(TypeName t) =>
        t.IsArray ? $"{Of(t.GetElementType())}[{new string(',', t.GetArrayRank() - 1)}]"
        : t.IsByRef ? Of(t.GetElementType()) + "&"
        : t.IsPointer ? Of(t.GetElementType()) + "*"
        : t.IsConstructedGenericType ? $"{t.GetGenericTypeDefinition().FullName}[{string.Join(", ", t.GetGenericArguments().Select(Of))}]"
        : t.FullName;

    private static string? Known(string assembly) =>
        assembly is "mscorlib" or "netstandard" or "System" || assembly.StartsWith("System.", StringComparison.Ordinal) ? null : assembly;
}
