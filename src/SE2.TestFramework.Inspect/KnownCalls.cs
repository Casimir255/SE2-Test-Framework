using Mono.Cecil;

namespace SE2.TestFramework.Inspect;

/// <summary>What the usual lookups of types and methods return: AccessTools, reflection, HarmonyMethod.</summary>
internal static class KnownCalls
{
    public static MethodValue MethodOf(MethodReference m)
    {
        var generic = m.DeclaringType as GenericInstanceType;
        return new MethodValue(new Target(TypeNames.Of(m.DeclaringType), TypeNames.AssemblyOf(m.DeclaringType), m.Name)
        {
            Parameters = string.Join(", ", m.Parameters.Select(p => TypeNames.Of(p.ParameterType, generic))),
        });
    }

    public static Value Create(MethodReference ctor, Value[] args, int id)
    {
        switch (ctor.DeclaringType.FullName)
        {
            case "HarmonyLib.Harmony":
                return new HarmonyValue((args.FirstOrDefault() as TextValue)?.Text);
            case "HarmonyLib.PatchProcessor":
                return new ProcessorValue(args.ElementAtOrDefault(1) ?? Value.Unknown, (args[0] as HarmonyValue)?.Id);
            case "HarmonyLib.HarmonyMethod":
                if (args.Length == 0)
                    return new PatchMethodValue(id, Value.Null, -1);
                if (args is [TypeValue type, ..])
                    return new PatchMethodValue(id, Find(type, Arg(ctor, args, "System.String"), Arg(ctor, args, "System.Type[]")), -1);
                return new PatchMethodValue(id, args[0], Arg(ctor, args, "System.Int32") is NumberValue n ? n.Number : -1);
        }
        // A delegate: the object, then the method.
        return ctor.Parameters is [_, { ParameterType.FullName: "System.IntPtr" }] && args[1] is MethodValue method ? method : Value.Unknown;
    }

    /// <summary>Null when the call is none of these.</summary>
    public static Value? Result(MethodReference called, Value[] args, int id)
    {
        Value first = args.FirstOrDefault() ?? Value.Unknown;
        Value text = Arg(called, args, "System.String") ?? Value.Null;
        Value? types = Arg(called, args, "System.Type[]");
        switch ($"{called.DeclaringType.FullName}.{called.Name}")
        {
            // The handle already is the type or method.
            case "System.Type.GetTypeFromHandle":
            case "System.Reflection.MethodBase.GetMethodFromHandle":
            case "System.Delegate.get_Method":
            case "System.Reflection.RuntimeReflectionExtensions.GetMethodInfo":
            // SymbolExtensions.GetMethodInfo(() => X.Y()) is an expression around the method.
            case "System.Linq.Expressions.Expression.Lambda":
            case "HarmonyLib.SymbolExtensions.GetMethodInfo":
                return first;
            case "System.Linq.Expressions.Expression.Call":
                return args.FirstOrDefault(a => a is MethodValue) ?? Value.Unknown;
            case "System.Array.Empty":
                return new ArrayValue(id, []);
            case "HarmonyLib.HarmonyMethod.op_Implicit":
                return new PatchMethodValue(id, first, -1);

            case "System.Type.GetType":
            case "HarmonyLib.AccessTools.TypeByName":
                return TypeOf(text, null);
            case "System.Type.get_Assembly":
                return first is TypeValue t ? new AssemblyValue(t.Assembly) : Value.Unknown;
            case "System.Reflection.Assembly.GetType":
                return TypeOf(text, (first as AssemblyValue)?.Name);
            case "System.Type.GetNestedType":
            case "HarmonyLib.AccessTools.Inner":
                return first is TypeValue outer && text is TextValue inner ? outer with { Name = $"{outer.Name}+{inner.Text}" } : Value.Unknown;
            case "System.Type.MakeByRefType":
                return Changed(first, "&");
            case "System.Type.MakePointerType":
                return Changed(first, "*");
            case "System.Type.MakeArrayType" when called.Parameters.Count == 0:
                return Changed(first, "[]");

            case "System.Type.GetMethod":
                return Find(first, text, types);
            case "System.Type.GetConstructor":
                return Find(first, new TextValue(".ctor"), types);
            case "System.Type.GetProperty":
                return first is TypeValue owner && text is TextValue property ? new PropertyValue(owner, property.Text) : Value.Unknown;
            case "System.Reflection.PropertyInfo.GetGetMethod" or "System.Reflection.PropertyInfo.get_GetMethod":
                return Accessor(first, "get_");
            case "System.Reflection.PropertyInfo.GetSetMethod" or "System.Reflection.PropertyInfo.get_SetMethod":
                return Accessor(first, "set_");

            case "HarmonyLib.Harmony.CreateProcessor":
                return new ProcessorValue(args.ElementAtOrDefault(1) ?? Value.Unknown, (first as HarmonyValue)?.Id);
        }
        if (called.DeclaringType.FullName == "HarmonyLib.PatchProcessor" && called.Name.StartsWith("Add", StringComparison.Ordinal))
            return first;
        if (called.DeclaringType.FullName != "HarmonyLib.AccessTools")
            return null;

        // Most take a type and a name, or both as "Type:Name".
        if (called.Parameters is [{ ParameterType.FullName: "System.String" }, ..] && first is TextValue { Text: var both } && both.Split(':') is [var typeName, var member])
            (first, text) = (TypeOf(new TextValue(typeName), null), new TextValue(member));
        switch (called.Name.Replace("Declared", ""))
        {
            case "Method":
                return Find(first, text, types);
            case "Constructor":
                return Arg(called, args, "System.Boolean") is NumberValue { Number: not 0 } ? Find(first, new TextValue(".cctor"), new ArrayValue(id, []))
                    : Find(first, new TextValue(".ctor"), types is null or NullValue ? new ArrayValue(id, []) : types);
            case "Property":
                return first is TypeValue owner && text is TextValue name ? new PropertyValue(owner, name.Text) : Value.Unknown;
            case "PropertyGetter":
                return first is TypeValue && text is TextValue ? Accessor(new PropertyValue((TypeValue)first, ((TextValue)text).Text), "get_") : Value.Unknown;
            case "PropertySetter":
                return first is TypeValue && text is TextValue ? Accessor(new PropertyValue((TypeValue)first, ((TextValue)text).Text), "set_") : Value.Unknown;
            case "IndexerGetter":
                return Find(first, new TextValue("get_Item"), types);
            case "IndexerSetter":
                return Find(first, new TextValue("set_Item"), types is ArrayValue ? Value.Null : types);
            case "EnumeratorMoveNext" or "AsyncMoveNext":
                return first is MethodValue m ? new MethodValue(m.Target with { Suffix = Behind }) : Value.Unknown;
        }
        return null;
    }

    /// <summary>The compiler moves the code of iterators and async methods to a hidden MoveNext.</summary>
    public const string Behind = " (its MoveNext)";

    public static Value TypeOf(Value name, string? assembly)
    {
        if (name is not TextValue { Text: var text })
            return Value.Unknown;
        var (type, named) = TypeNames.Parse(text);
        return new TypeValue(type, named ?? assembly);
    }

    /// <summary>The argument types as text. Null when the value is no constant list of types.</summary>
    public static string? TypeList(Value? types) =>
        types is ArrayValue array && array.Items.All(i => i is TypeValue) ? string.Join(", ", array.Items.Select(i => ((TypeValue)i).Name)) : null;

    /// <summary>Without types it means "the only one with that name".</summary>
    private static Value Find(Value type, Value? name, Value? types)
    {
        if (type is not TypeValue t || name is not TextValue n)
            return new UnknownValue(type is UnknownValue { Why: { Length: > 0 } why } ? why : "");
        var target = new Target(t.Name, t.Assembly, n.Text);
        return new MethodValue(types is null or NullValue ? target
            : TypeList(types) is { } list ? target with { Parameters = list }
            : target with { OverloadUnknown = true });
    }

    private static Value Accessor(Value property, string prefix) =>
        property is PropertyValue p ? new MethodValue(new Target(p.Type.Name, p.Type.Assembly, prefix + p.Name)
        {
            // Only indexers have parameters.
            Parameters = prefix == "get_" && p.Name != "Item" ? "" : null,
        }) : Value.Unknown;

    private static Value Changed(Value type, string suffix) => type is TypeValue t ? t with { Name = t.Name + suffix } : Value.Unknown;

    /// <summary>The first argument whose parameter has this type.</summary>
    private static Value? Arg(MethodReference called, Value[] args, string type)
    {
        for (int i = 0; i < called.Parameters.Count; i++)
            if (called.Parameters[i].ParameterType.FullName == type)
                return args[args.Length - called.Parameters.Count + i];
        return null;
    }
}
