using System.Collections;
using System.Reflection;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Agent;

/// <summary>
/// Every Harmony patch in this process. A plugin may bring its own copy of 0Harmony.dll, and each copy can keep
/// its own list, so all of them are read, through reflection. No game types and no Harmony types here, so the
/// offline tests run it too. Checked against Harmony 2.3.6 and 2.4.3 by decompile.
/// </summary>
internal static class PatchReader
{
    private const BindingFlags AnyStatic = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
    private const BindingFlags AnyInstance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    /// <summary>The lists of a HarmonyLib.Patches object. The inner ones came with Harmony 2.4.</summary>
    private static readonly (string Field, string Kind)[] Lists =
    [
        ("Prefixes", PatchKinds.Prefix), ("Postfixes", PatchKinds.Postfix), ("Transpilers", PatchKinds.Transpiler),
        ("Finalizers", PatchKinds.Finalizer), ("InnerPrefixes", PatchKinds.InnerPrefix), ("InnerPostfixes", PatchKinds.InnerPostfix),
    ];

    private sealed class Found(string target, string? assembly)
    {
        public string Target { get; } = target;
        public string? Assembly { get; } = assembly;
        public List<PatchEntry> Patches { get; } = new();
    }

    /// <summary><paramref name="loaded"/> is every assembly in the process, <paramref name="agent"/> the one whose patches are the agent's.</summary>
    public static PatchesResult Read(IReadOnlyCollection<Assembly> loaded, Assembly agent, PatchesParams filter)
    {
        var methods = new Dictionary<MethodBase, Found>();
        var unknown = new List<PatchUnknown>();
        var states = SharedStates(loaded);
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var done = new HashSet<object>(ReferenceEqualityComparer.Instance);
        AssemblyName? own = agent.GetReferencedAssemblies().FirstOrDefault(n => n.Name == "0Harmony");

        // The agent's own copy first: it is in use for sure.
        foreach (Assembly copy in loaded.Where(IsHarmony).OrderBy(a => a.FullName == own?.FullName ? 0 : 1))
        {
            // Copies often share one list. One that is left when every list is read has patched nothing. Don't touch
            // it: its first use would add a second shared list, and Harmony 2.4 refuses to start when it finds two.
            if (states.Count > 0 && states.All(done.Contains) && StateField(copy) != null)
                continue;
            try
            {
                bool complete = ReadCopy(copy, loaded, agent, methods, unknown);
                if (StateField(copy)?.GetValue(null) is not { } state)
                    continue;
                seen.Add(state);
                if (complete)
                    done.Add(state);
            }
            catch (Exception ex)
            {
                unknown.Add(new PatchUnknown { Where = Describe(copy), Reason = $"This copy of Harmony can't be read, so patches made with it are missing: {Message(ex)}" });
            }
        }
        if (states.Count(s => !seen.Contains(s)) is > 0 and int left)
            unknown.Add(new PatchUnknown { Where = "Harmony", Reason = $"{left} list(s) of patches belong to no copy of Harmony that could be read, so patches are missing." });

        return PatchRules.Result(methods.Values.Select(m => new PatchedMethod { Target = m.Target, Assembly = m.Assembly, Patches = m.Patches }), unknown, filter);
    }

    /// <summary>By name, or by content when it was merged into a plugin.</summary>
    private static bool IsHarmony(Assembly a)
    {
        try { return !a.IsDynamic && (a.GetName().Name == "0Harmony" || a.GetType("HarmonyLib.PatchProcessor", false) != null); }
        catch (Exception) { return false; }
    }

    /// <summary>Harmony keeps its patches in a small generated assembly, so that copies can share them.</summary>
    private static HashSet<object> SharedStates(IEnumerable<Assembly> loaded)
    {
        var found = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (Assembly a in loaded)
        {
            try
            {
                if (a.GetName().Name == "HarmonySharedState" && a.GetType("HarmonySharedState", false)?.GetField("state", AnyStatic)?.GetValue(null) is { } state)
                    found.Add(state);
            }
            catch (Exception) { /* only used to tell when everything is read */ }
        }
        return found;
    }

    private static FieldInfo? StateField(Assembly copy)
    {
        try { return copy.GetType("HarmonyLib.HarmonySharedState", false)?.GetField("state", AnyStatic); }
        catch (Exception) { return null; }
    }

    /// <summary>False when some methods could not be read.</summary>
    private static bool ReadCopy(Assembly copy, IReadOnlyCollection<Assembly> loaded, Assembly agent, Dictionary<MethodBase, Found> methods, List<PatchUnknown> unknown)
    {
        Type? processor = copy.GetType("HarmonyLib.PatchProcessor", false);
        MethodInfo? all = processor?.GetMethod("GetAllPatchedMethods", BindingFlags.Public | BindingFlags.Static, []);
        MethodInfo? info = processor?.GetMethod("GetPatchInfo", BindingFlags.Public | BindingFlags.Static, [typeof(MethodBase)]);
        if (all == null || info == null)
            throw new NotSupportedException("it is not a Harmony 2.");

        bool complete = true;
        foreach (MethodBase target in ((IEnumerable)all.Invoke(null, null)!).Cast<MethodBase>().ToList())
        {
            string name = "a method";
            try
            {
                name = MethodName(target);
                // No patches: they were removed again.
                if (info.Invoke(null, [target]) is not { } patches)
                    continue;
                var entries = new List<PatchEntry>();
                foreach (var (field, kind) in Lists)
                    if (patches.GetType().GetField(field)?.GetValue(patches) is IEnumerable list)
                        foreach (object patch in list)
                            entries.Add(Entry(kind, patch, name, loaded, agent, unknown));
                if (entries.Count == 0)
                    continue;

                if (!methods.TryGetValue(target, out Found? found))
                    methods.Add(target, found = new Found(name + Parameters(target, name, unknown), target.Module.Assembly.GetName().Name));
                // Another copy may already have shown the same ones.
                found.Patches.AddRange(entries.Except(found.Patches).ToList());
            }
            catch (Exception ex)
            {
                complete = false;
                unknown.Add(new PatchUnknown { Where = name, Reason = $"Its patches can't be read with {Describe(copy)}: {Message(ex)}" });
            }
        }
        return complete;
    }

    private static PatchEntry Entry(string kind, object patch, string target, IEnumerable<Assembly> loaded, Assembly agent, List<PatchUnknown> unknown)
    {
        Type type = patch.GetType();
        string? owner = type.GetField("owner")?.GetValue(patch) as string;
        int priority = type.GetField("priority")?.GetValue(patch) is int p ? p : PatchEntry.NormalPriority;
        try
        {
            var method = (MethodInfo)type.GetProperty("PatchMethod")!.GetValue(patch)!;
            Assembly plugin = method.Module.Assembly;
            return new PatchEntry
            {
                Kind = kind,
                Plugin = plugin.GetName().Name ?? "",
                Method = MethodName(method),
                Owner = owner,
                Priority = priority,
                CanSkip = kind == PatchKinds.Prefix && method.ReturnType == typeof(bool),
                Agent = plugin == agent,
            };
        }
        catch (Exception ex)
        {
            // Harmony only stores the module's id and a token. The module alone still gives the plugin.
            string? id = type.GetField("moduleGUID", AnyInstance)?.GetValue(patch) as string;
            Assembly? plugin = loaded.FirstOrDefault(a => !a.IsDynamic && HasModule(a, id));
            unknown.Add(new PatchUnknown { Plugin = plugin?.GetName().Name, Where = target, Reason = $"The {kind} of {owner ?? "?"} can't be resolved: {Message(ex)}" });
            return new PatchEntry { Kind = kind, Plugin = plugin?.GetName().Name ?? "", Method = "?", Owner = owner, Priority = priority, Agent = plugin == agent, Note = "can't be resolved" };
        }
    }

    private static bool HasModule(Assembly a, string? id)
    {
        try { return id != null && a.ManifestModule.ModuleVersionId.ToString() == id; }
        catch (Exception) { return false; }
    }

    // ---------------- names ----------------

    private static string MethodName(MethodBase m)
    {
        string name = m.DeclaringType is { } type ? $"{TypeName(type)}.{m.Name}" : m.Name;
        return m is MethodInfo { IsGenericMethod: true } ? $"{name}[{string.Join(", ", m.GetGenericArguments().Select(TypeName))}]" : name;
    }

    private static string Parameters(MethodBase m, string name, List<PatchUnknown> unknown)
    {
        try { return $"({string.Join(", ", m.GetParameters().Select(p => TypeName(p.ParameterType)))})"; }
        catch (Exception ex)
        {
            unknown.Add(new PatchUnknown { Where = name, Reason = $"Its parameter types can't be resolved: {Message(ex)}" });
            return "(?)";
        }
    }

    /// <summary>Like Type.FullName, but without the assemblies of generic arguments.</summary>
    internal static string TypeName(Type t)
    {
        if (t.HasElementType)
            return TypeName(t.GetElementType()!) + (t.IsByRef ? "&" : t.IsPointer ? "*" : $"[{new string(',', t.GetArrayRank() - 1)}]");
        if (t.IsGenericParameter)
            return t.Name;
        if (t.IsConstructedGenericType)
            return $"{t.GetGenericTypeDefinition().FullName}[{string.Join(", ", t.GetGenericArguments().Select(TypeName))}]";
        return t.FullName ?? t.Name;
    }

    private static string Describe(Assembly a)
    {
        string file = "";
        try { file = a.Location; }
        catch (Exception) { }
        return $"{a.GetName().Name} {a.GetName().Version}{(file.Length > 0 ? $" ({file})" : "")}";
    }

    private static string Message(Exception ex) => ex is TargetInvocationException { InnerException: { } inner } ? Message(inner)
        : ex is TypeInitializationException { InnerException: { } cause } ? Message(cause) : $"{ex.GetType().Name}: {ex.Message}";
}
