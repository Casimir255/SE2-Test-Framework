using Mono.Cecil;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Inspect;

/// <summary>
/// The patches of one plugin file: [HarmonyPatch] classes, harmony.Patch(...) and PatchProcessor calls, and the
/// Feature.Prefix/Postfix declarations of SE2Core. What can't be worked out goes to Unknown.
/// </summary>
internal sealed class PluginReader
{
    private const string Feature = "SE2Core.Feature";
    /// <summary>This framework's own plugin. As in the running game, its patches are no conflict.</summary>
    private const string Agent = "SE2.TestFramework.Agent";

    // In the order Harmony checks them. A reverse patch doesn't change the original.
    private static readonly (string Name, string? Kind)[] Kinds =
    [
        ("Prefix", PatchKinds.Prefix), ("Postfix", PatchKinds.Postfix), ("Transpiler", PatchKinds.Transpiler), ("Finalizer", PatchKinds.Finalizer),
        ("ReversePatch", null), ("InnerPrefix", PatchKinds.InnerPrefix), ("InnerPostfix", PatchKinds.InnerPostfix),
    ];

    /// <summary>The order of Harmony.Patch's parameters after the original.</summary>
    private static readonly string[] PatchArguments =
        [PatchKinds.Prefix, PatchKinds.Postfix, PatchKinds.Transpiler, PatchKinds.Finalizer, PatchKinds.InnerPrefix, PatchKinds.InnerPostfix];

    private readonly ModuleDefinition _module;
    private readonly string _plugin;
    private readonly List<TypeDefinition> _types;
    private readonly Dictionary<string, TypeDefinition> _byName;
    private readonly CodeReader _code;
    /// <summary>The ids of the Harmony objects it makes. Null: not constant.</summary>
    private readonly HashSet<string?> _owners = new();
    private readonly List<FoundPatch> _patches = new();

    public List<PatchUnknown> Unknown { get; } = new();

    /// <summary>With the owner filled in where the plugin has only one Harmony id.</summary>
    public IEnumerable<FoundPatch> Patches
    {
        get
        {
            string? only = _owners.Count == 1 ? _owners.Single() : null;
            return _patches.Select(p => p with { Entry = p.Entry with { Owner = p.Entry.Owner ?? only, Agent = p.Entry.Plugin == Agent } });
        }
    }

    public PluginReader(ModuleDefinition module)
    {
        _module = module;
        _plugin = module.Assembly.Name.Name;
        // Not Harmony itself, in case it was merged into the plugin.
        _types = module.GetTypes().Where(t => !Outermost(t).Namespace.StartsWith("HarmonyLib", StringComparison.Ordinal)).ToList();
        _byName = _types.DistinctBy(t => TypeNames.Of(t)).ToDictionary(t => TypeNames.Of(t));
        // Feature applies what the plugin declares with it: its own calls say nothing.
        _code = new CodeReader(_types, t => TypeNames.Of(Outermost(t)) == Feature);
    }

    public void Read()
    {
        _code.Run(OnCall);
        foreach (var (method, reason) in _code.Unreadable)
            Add(Name(method), $"Its code can't be read: {reason}");
        foreach (TypeDefinition type in _types)
        {
            try { ReadClass(type); }
            catch (Exception ex) { Add(TypeNames.Of(type), $"Its Harmony attributes can't be read: {ex.Message}"); }
        }
        if (_module.GetTypeReferences().Any(t => t.Namespace == "Harmony" && t.Scope.Name == "0Harmony"))
            Add(_module.Name, "It uses Harmony 1, which is not looked at.");
        if (_module.GetTypeReferences().Any(t => t.Namespace.StartsWith("MonoMod.RuntimeDetour", StringComparison.Ordinal)))
            Add(_module.Name, "It uses MonoMod hooks, which are not looked at.");
    }

    private void Add(string where, string reason) => Unknown.Add(new PatchUnknown { Plugin = _plugin, Where = where, Reason = reason });

    // ---------------- attributes ----------------

    private void ReadClass(TypeDefinition type)
    {
        // Attributes are inherited, and a base class's come last.
        List<TypeDefinition> bases = WithBases(type);
        PatchAttributes container = PatchAttributes.Of(bases);
        string name = TypeNames.Of(type);
        if (!container.Any)
        {
            foreach (MethodDefinition m in type.Methods.Where(m => PatchAttributes.Of([m]).Has("Patch")))
                Add(Name(m), "It has [HarmonyPatch], but its class has not, so PatchAll skips it.");
            return;
        }
        if (bases[^1].BaseType is { FullName: not "System.Object" } outside && outside.Scope is not ModuleDefinition)
            Add(name, $"Harmony also uses the attributes of its base class {TypeNames.Of(outside)}, which is in another file.");

        var methods = new List<(MethodDefinition Method, string Kind, PatchAttributes Attributes)>();
        foreach (MethodDefinition m in type.Methods)
        {
            PatchAttributes own = PatchAttributes.Of([m]);
            var match = Kinds.FirstOrDefault(k => m.Name == k.Name || own.Has(k.Name));
            if (match.Kind != null)
                methods.Add((m, match.Kind, own));
            else if (match.Name == null && own.Has("Patch"))
                Add(Name(m), "It has [HarmonyPatch], but doesn't say prefix, postfix, transpiler or finalizer, so Harmony ignores it.");
        }
        if (methods.Count == 0)
            return;
        string kinds = string.Join(", ", methods.Select(m => m.Kind).Distinct());

        MethodDefinition? Helper(string helper) => bases.SelectMany(b => b.Methods).FirstOrDefault(m => PatchAttributes.Of([m]).Has(helper))
            ?? bases.SelectMany(b => b.Methods).FirstOrDefault(m => m.Name == helper);
        if (container.Has("PatchAll"))
        {
            Add(name, $"[HarmonyPatchAll]: {kinds} on every method of {container.TypeName ?? "a class"}, whichever those are.");
            return;
        }
        if ((Helper("TargetMethods") ?? Helper("TargetMethod")) is { } decides)
        {
            string hint = _code.Returned(decides) is MethodValue seen ? $" It looks like {seen.Target.Text}." : "";
            Add(Name(decides), $"The target of its {kinds} is decided at run time.{hint}");
            return;
        }

        string? note = Helper("Prepare") != null ? "its Prepare method can leave it out" : null;
        foreach (var (method, kind, own) in methods)
        {
            PatchAttributes all = container.With(own);
            if (all.Custom != null)
            {
                Add(Name(method), $"The attribute {all.Custom} is the plugin's own: what this {kind} is for isn't known.");
            }
            else if (all.Original(out string problem) is { } target)
            {
                _patches.Add(new FoundPatch(target, new PatchEntry
                {
                    Kind = kind,
                    Plugin = _plugin,
                    Method = $"{name}.{method.Name}",
                    Priority = PriorityOf(all.Priority),
                    CanSkip = kind == PatchKinds.Prefix && ReturnsBool(method),
                    Note = note,
                }));
            }
            else
            {
                Add(Name(method), $"{problem} The target of this {kind} isn't known.");
            }
        }
    }

    /// <summary>The class and its base classes in this file.</summary>
    private List<TypeDefinition> WithBases(TypeDefinition type)
    {
        var all = new List<TypeDefinition>();
        for (TypeDefinition? t = type; t != null && !all.Contains(t); t = t.BaseType is { } b ? _byName.GetValueOrDefault(TypeNames.Of(b.GetElementType())) : null)
            all.Add(t);
        return all;
    }

    // ---------------- calls ----------------

    private void OnCall(MethodDefinition from, MethodReference called, Value[] args)
    {
        switch (called.DeclaringType.FullName)
        {
            case "HarmonyLib.Harmony" when called.Name == ".ctor":
                _owners.Add((args.LastOrDefault() as TextValue)?.Text);
                break;
            case "HarmonyLib.Harmony" when called.Name == "Patch" && args.Length >= 2:
                for (int i = 2; i < args.Length; i++)
                    if (args[i] is not NullValue)
                        Manual(from, args[1], PatchArguments.ElementAtOrDefault(i - 2) ?? "patch", args[i], (args[0] as HarmonyValue)?.Id);
                break;
            case "HarmonyLib.PatchProcessor" when called.Name.StartsWith("Add", StringComparison.Ordinal) && args.Length == 2:
                string? kind = Kinds.FirstOrDefault(k => "Add" + k.Name == called.Name).Kind;
                if (kind != null && args[1] is not NullValue)
                    Manual(from, (args[0] as ProcessorValue)?.Target ?? Value.Unknown, kind, args[1], (args[0] as ProcessorValue)?.Owner);
                break;
            case Feature when called.Name is "Prefix" or "Postfix" && args.Length >= 5:
                Declared(from, called.Name == "Prefix" ? PatchKinds.Prefix : PatchKinds.Postfix, args);
                break;
        }
    }

    private void Manual(MethodDefinition from, Value original, string kind, Value patch, string? owner)
    {
        int priority = patch is PatchMethodValue p ? p.Priority : -1;
        Value method = patch is PatchMethodValue made ? made.Method : patch;
        string? patchName = method is MethodValue m ? $" {m.Target.Type}.{m.Target.Method}" : null;
        if (original is not MethodValue { Target: var target })
            Add(Name(from), $"The target of its {kind}{patchName} isn't constant{Why(original)}.");
        else if (patchName == null)
            Add(Name(from), $"It patches {target.Text}, but which {kind} isn't constant{Why(method)}.");
        else
            Found(from, target, kind, ((MethodValue)method).Target, priority, owner, null);
    }

    /// <summary>f.Prefix(typeof(T) or "Full.Type", "Method", typeof(Hooks), "Patch", args, pick, allOverloads). Names may be "New|Old".</summary>
    private void Declared(MethodDefinition from, string kind, Value[] args)
    {
        Value Arg(int i) => i < args.Length ? args[i] : Value.Null;
        if (Arg(3) is not TypeValue hooks || Arg(4) is not TextValue patch)
        {
            Add(Name(from), $"The patch method of a {kind} declared here isn't constant.");
            return;
        }
        List<TypeValue> types = Arg(1) switch
        {
            TypeValue t => [t],
            TextValue names => Names(names).Select(n => (TypeValue)KnownCalls.TypeOf(new TextValue(n), null)).ToList(),
            _ => [],
        };
        if (types.Count == 0 || Arg(2) is not TextValue methods)
        {
            Add(Name(from), $"The target of its {kind} {hooks.Name}.{patch.Text} isn't constant{Why(types.Count == 0 ? Arg(1) : Arg(2))}.");
            return;
        }

        string? parameters = KnownCalls.TypeList(Arg(5));
        bool every = Arg(7) is NumberValue { Number: not 0 };
        bool picked = Arg(6) is not NullValue || (Arg(5) is not NullValue && parameters == null) || Arg(7) is UnknownValue;
        var targets = (from type in types
                       from name in Names(methods)
                       select new Target(type.Name, type.Assembly, name)
                       {
                           Parameters = picked || every ? null : parameters,
                           EveryOverload = every && !picked,
                           OverloadUnknown = picked,
                       }).ToList();
        string? note = targets.Count > 1 ? $"only if this is the first of {(Arg(1) as TextValue)?.Text ?? types[0].Name}, {methods.Text} that exists"
            : every ? "every overload" : null;
        foreach (Target target in targets)
        {
            Found(from, target, kind, new Target(hooks.Name, hooks.Assembly, patch.Text), -1, null, note);
            // Feature adds this to every method it patches.
            if (_byName.TryGetValue(Feature, out TypeDefinition? feature) && feature.Methods.Any(m => m.Name == "Guard"))
                _patches.Add(new FoundPatch(Here(target), new PatchEntry { Kind = PatchKinds.Finalizer, Plugin = _plugin, Method = Feature + ".Guard", Note = note }));
        }
    }

    private static IEnumerable<string> Names(TextValue names) => names.Text.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    /// <summary>A type found by name may be the plugin's own.</summary>
    private Target Here(Target target) => target.Assembly == null && _byName.ContainsKey(target.Type) ? target with { Assembly = _plugin } : target;

    private void Found(MethodDefinition from, Target target, string kind, Target patch, int priority, string? owner, string? note)
    {
        if (target.OverloadUnknown)
            Add(Name(from), $"Which overload of {target.Type}.{target.Method} its {kind} is for isn't constant.");

        MethodDefinition? method = null;
        if (_byName.TryGetValue(patch.Type, out TypeDefinition? type))
        {
            var candidates = WithBases(type).SelectMany(t => t.Methods).Where(m => m.Name == patch.Method).ToList();
            method = candidates.Find(m => patch.Parameters != null && string.Join(", ", m.Parameters.Select(p => TypeNames.Of(p.ParameterType))) == patch.Parameters)
                ?? candidates.FirstOrDefault();
        }
        bool prefix = kind == PatchKinds.Prefix;
        if (method == null && prefix)
        {
            Add(Name(from), $"The prefix {patch.Type}.{patch.Method} is not in this file, so it isn't known whether it can skip {target.Text}.");
            note ??= "may return bool";
        }
        _patches.Add(new FoundPatch(Here(target), new PatchEntry
        {
            Kind = kind,
            Plugin = method == null ? patch.Assembly ?? _plugin : _plugin,
            Method = $"{patch.Type}.{patch.Method}",
            Owner = owner,
            // The patch method's own [HarmonyPriority] counts too.
            Priority = PriorityOf(priority >= 0 || method == null ? priority : PatchAttributes.Of([method]).Priority),
            CanSkip = prefix && method != null && ReturnsBool(method),
            Note = note,
        }));
    }

    // ---------------- helpers ----------------

    private static string Why(Value value) => value is UnknownValue { Why: { Length: > 0 } why } ? $": it comes from {why}" : "";

    private static int PriorityOf(int set) => set < 0 ? PatchEntry.NormalPriority : set;

    private static bool ReturnsBool(MethodDefinition m) => m.ReturnType.FullName == "System.Boolean";

    /// <summary>Without what the compiler adds for lambdas and closures: Hooks+&lt;&gt;c.&lt;Declare&gt;b__0_1 is Hooks.Declare.</summary>
    private static string Name(MethodDefinition m)
    {
        TypeDefinition type = m.DeclaringType;
        string name = m.Name;
        while (type.Name.StartsWith('<') && type.DeclaringType != null)
        {
            // An iterator's or async method's class has the method's name.
            if (type.Name.IndexOf('>') is > 1 and int end)
                name = type.Name[1..end];
            type = type.DeclaringType;
        }
        // Lambdas in there are named <Method>b__0, and an async lambda's class <<Method>b__0>d.
        name = name.TrimStart('<');
        if (name != m.Name && name.IndexOf('>') is > 0 and int close)
            name = name[..close];
        return $"{TypeNames.Of(type)}.{name}";
    }

    private static TypeDefinition Outermost(TypeDefinition t)
    {
        while (t.DeclaringType != null)
            t = t.DeclaringType;
        return t;
    }
}
