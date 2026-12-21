using Mono.Cecil;
using Mono.Cecil.Cil;

namespace SE2.TestFramework.Inspect;

/// <summary>
/// Follows constants through a module's code without running it: strings, types, arrays, and the methods looked up
/// with them. Where ways through the code meet with different values, the value is unknown.
/// </summary>
internal sealed class CodeReader
{
    /// <summary>Fields and methods that use each other's constants need more than one round.</summary>
    private const int Rounds = 4;

    private sealed record State(List<Value> Stack, Value[] Locals)
    {
        public State Copy() => new([.. Stack], [.. Locals]);
    }

    private readonly List<TypeDefinition> _types;
    private readonly Func<TypeDefinition, bool> _skip;
    /// <summary>Which code a virtual call of these runs depends on the object.</summary>
    private readonly HashSet<string> _overridden;
    private Dictionary<string, Value> _known = new();
    private Dictionary<string, Value> _next = new();
    private Action<MethodDefinition, MethodReference, Value[]>? _onCall;

    /// <summary>Methods whose code could not be read, and why.</summary>
    public List<(MethodDefinition Method, string Reason)> Unreadable { get; } = new();

    public CodeReader(List<TypeDefinition> types, Func<TypeDefinition, bool> skip)
    {
        _types = types;
        _skip = skip;
        _overridden = [.. types.SelectMany(t => t.Methods.SelectMany(m => Overridden(t, m)))];
    }

    /// <summary>The methods without parameters that this one takes the place of, in this module.</summary>
    private static IEnumerable<string> Overridden(TypeDefinition type, MethodDefinition method)
    {
        if (!method.IsVirtual || method.HasParameters)
            yield break;
        foreach (MethodReference named in method.Overrides)
            yield return named.FullName;
        foreach (TypeDefinition above in Above(type))
            if (above.IsInterface || !method.IsNewSlot)
                foreach (MethodDefinition same in above.Methods.Where(m => m.IsVirtual && !m.HasParameters && m.Name == method.Name))
                    yield return same.FullName;
    }

    /// <summary>Base classes and interfaces, as far as this module has them.</summary>
    private static IEnumerable<TypeDefinition> Above(TypeDefinition type) =>
        type.Interfaces.Select(i => i.InterfaceType).Append(type.BaseType).Select(t => t is GenericInstanceType g ? g.ElementType : t).OfType<TypeDefinition>()
            .SelectMany(t => Above(t).Prepend(t));

    /// <summary>Calls <paramref name="onCall"/> for every call in the module, with the arguments (first the object, unless it is static).</summary>
    public void Run(Action<MethodDefinition, MethodReference, Value[]> onCall)
    {
        for (int round = 1; round <= Rounds; round++)
        {
            _next = new();
            _onCall = round == Rounds ? onCall : null;
            foreach (TypeDefinition type in _types.Where(t => !_skip(t)))
            {
                foreach (MethodDefinition method in type.Methods)
                {
                    try
                    {
                        if (method.HasBody)
                            Read(method);
                    }
                    catch (Exception ex)
                    {
                        if (round == Rounds)
                            Unreadable.Add((method, ex.Message));
                    }
                }
            }
            _known = _next;
        }
    }

    /// <summary>What a method without parameters returns.</summary>
    public Value Returned(MethodReference method) => _known.GetValueOrDefault(method.FullName, Value.Unknown);

    private void Read(MethodDefinition method)
    {
        var code = method.Body.Instructions;
        var index = new Dictionary<Instruction, int>();
        for (int i = 0; i < code.Count; i++)
            index[code[i]] = i;
        // Null: past the end.
        int At(Instruction? i) => i == null ? code.Count : index[i];
        var handlers = method.Body.ExceptionHandlers
            .Select(h => (From: At(h.TryStart), To: At(h.TryEnd), Start: At(h.HandlerStart), Filter: h.FilterStart == null ? -1 : At(h.FilterStart),
                Stack: h.HandlerType is ExceptionHandlerType.Catch or ExceptionHandlerType.Filter ? 1 : 0)).ToList();

        var states = new State?[code.Count];
        var work = new Queue<int>();
        void Flow(int to, State state)
        {
            if (to >= code.Count)
                return;
            if (states[to] is not { } old)
            {
                states[to] = state.Copy();
                work.Enqueue(to);
                return;
            }
            if (old.Stack.Count != state.Stack.Count)
                throw new InvalidDataException("Its code is not valid.");
            bool changed = false;
            void Merge(IList<Value> into, IList<Value> from)
            {
                for (int i = 0; i < into.Count; i++)
                {
                    Value merged = Value.Merge(into[i], from[i]);
                    if (merged.Equals(into[i]))
                        continue;
                    into[i] = merged;
                    changed = true;
                }
            }
            Merge(old.Stack, state.Stack);
            Merge(old.Locals, state.Locals);
            if (changed)
                work.Enqueue(to);
        }

        Flow(0, new State([], Enumerable.Repeat(Value.Unknown, method.Body.Variables.Count).ToArray()));
        while (work.TryDequeue(out int i))
        {
            State state = states[i]!.Copy();
            void Protect()
            {
                foreach (var h in handlers.Where(h => i >= h.From && i < h.To))
                {
                    var caught = new State([.. Enumerable.Repeat(Value.Unknown, h.Stack)], state.Locals);
                    Flow(h.Start, caught);
                    if (h.Filter >= 0)
                        Flow(h.Filter, caught);
                }
            }
            Protect();
            Step(method, code[i], state, null);
            Protect();

            Instruction at = code[i];
            if (at.Operand is Instruction jump)
                Flow(index[jump], state);
            foreach (Instruction jumpTo in at.Operand as Instruction[] ?? [])
                Flow(index[jumpTo], state);
            if (at.OpCode.FlowControl is not (FlowControl.Branch or FlowControl.Return or FlowControl.Throw))
                Flow(i + 1, state);
        }

        // Only now every value is final.
        for (int i = 0; i < code.Count; i++)
            if (states[i] is { } state)
                Step(method, code[i], state.Copy(), _next);
    }

    /// <summary>Applies one instruction. With <paramref name="stores"/> it also records fields, returned values and calls.</summary>
    private void Step(MethodDefinition method, Instruction at, State state, Dictionary<string, Value>? stores)
    {
        List<Value> stack = state.Stack;
        int id = (method.MetadataToken.ToInt32() << 12) ^ at.Offset;
        Value Pop()
        {
            Value top = stack[^1];
            stack.RemoveAt(stack.Count - 1);
            return top;
        }
        void Store(string name, Value value)
        {
            if (stores != null)
                stores[name] = stores.TryGetValue(name, out Value? other) ? Value.Merge(other, value) : value;
        }
        // An array or patch method is one object, however many places hold it.
        void Replace(Func<Value, bool> same, Value now)
        {
            for (int i = 0; i < stack.Count; i++)
                if (same(stack[i])) stack[i] = now;
            for (int i = 0; i < state.Locals.Length; i++)
                if (same(state.Locals[i])) state.Locals[i] = now;
        }

        switch (at.OpCode.Code)
        {
            case Code.Ldnull:
                stack.Add(Value.Null);
                return;
            case Code.Ldstr:
                stack.Add(new TextValue((string)at.Operand));
                return;
            case >= Code.Ldc_I4_M1 and <= Code.Ldc_I4_8:
                stack.Add(new NumberValue(at.OpCode.Code - Code.Ldc_I4_0));
                return;
            case Code.Ldc_I4 or Code.Ldc_I4_S:
                stack.Add(new NumberValue(Convert.ToInt32(at.Operand)));
                return;
            case Code.Ldtoken or Code.Ldftn:
                stack.Add(Token(at.Operand));
                return;
            case Code.Ldvirtftn:
                Pop();
                stack.Add(Token(at.Operand));
                return;
            case Code.Dup:
                stack.Add(stack[^1]);
                return;
            case Code.Castclass or Code.Isinst or Code.Box or Code.Unbox_Any:
                return;

            case Code.Ldarg or Code.Ldarg_S or Code.Ldarg_0 or Code.Ldarg_1 or Code.Ldarg_2 or Code.Ldarg_3:
                stack.Add(new UnknownValue("a parameter"));
                return;
            case Code.Ldloc or Code.Ldloc_S or Code.Ldloc_0 or Code.Ldloc_1 or Code.Ldloc_2 or Code.Ldloc_3:
                stack.Add(state.Locals[Local(at)]);
                return;
            case Code.Stloc or Code.Stloc_S or Code.Stloc_0 or Code.Stloc_1 or Code.Stloc_2 or Code.Stloc_3:
                state.Locals[Local(at)] = Pop();
                return;
            case Code.Ldloca or Code.Ldloca_S:
                // Whoever gets the address may change it.
                state.Locals[Local(at)] = Value.Unknown;
                stack.Add(Value.Unknown);
                return;

            case Code.Ldsfld:
                stack.Add(Field((FieldReference)at.Operand));
                return;
            case Code.Ldfld:
                Pop();
                stack.Add(Field((FieldReference)at.Operand));
                return;
            case Code.Ldsflda or Code.Ldflda:
                if (at.OpCode.Code == Code.Ldflda)
                    Pop();
                Store(((FieldReference)at.Operand).FullName, Value.Unknown);
                stack.Add(Value.Unknown);
                return;
            case Code.Stsfld:
                Store(((FieldReference)at.Operand).FullName, Pop());
                return;
            case Code.Stfld:
            {
                var field = (FieldReference)at.Operand;
                Value value = Pop();
                if (Pop() is PatchMethodValue made)
                    Replace(v => v is PatchMethodValue p && p.Id == made.Id, field.Name switch
                    {
                        "priority" => value is NumberValue n ? made with { Priority = n.Number } : made,
                        "method" => made with { Method = value },
                        _ => made,
                    });
                else
                    Store(field.FullName, value);
                return;
            }

            case Code.Newarr:
                stack.Add(Pop() is NumberValue { Number: >= 0 and <= 256 } size
                    ? new ArrayValue(id, Enumerable.Repeat(Value.Null, size.Number).ToArray()) : Value.Unknown);
                return;
            case >= Code.Stelem_I and <= Code.Stelem_Ref or Code.Stelem_Any:
            {
                Value item = Pop(), place = Pop();
                if (Pop() is ArrayValue array)
                {
                    Value[] items = place is NumberValue n && n.Number >= 0 && n.Number < array.Items.Length
                        ? array.Items.Select((old, i) => i == n.Number ? item : old).ToArray()
                        : Enumerable.Repeat(Value.Unknown, array.Items.Length).ToArray();
                    Replace(v => v is ArrayValue a && a.Id == array.Id, new ArrayValue(array.Id, items));
                }
                return;
            }
            case >= Code.Ldelem_I1 and <= Code.Ldelem_Ref or Code.Ldelem_Any:
            {
                Value place = Pop();
                stack.Add(Pop() is ArrayValue array && place is NumberValue n && n.Number >= 0 && n.Number < array.Items.Length ? array.Items[n.Number] : Value.Unknown);
                return;
            }

            case Code.Call or Code.Callvirt or Code.Newobj:
            {
                var called = (MethodReference)at.Operand;
                bool create = at.OpCode.Code == Code.Newobj;
                var args = new Value[called.Parameters.Count + (called.HasThis && !create ? 1 : 0)];
                for (int i = args.Length - 1; i >= 0; i--)
                    args[i] = Pop();
                if (stores != null)
                    _onCall?.Invoke(method, called, args);
                // The other way to here, where it is set, may not have been followed yet.
                if (args.Any(a => a is NotSetValue) && (create || !IsVoid(called.ReturnType)))
                    stack.Add(Value.NotSet);
                else if (create)
                    stack.Add(KnownCalls.Create(called, args, id));
                else if (at.OpCode.Code == Code.Callvirt && !IsVoid(called.ReturnType) && _overridden.Contains(called.FullName))
                    stack.Add(new UnknownValue($"{called.Name}, which another class overrides"));
                else if (!IsVoid(called.ReturnType))
                    stack.Add(KnownCalls.Result(called, args, id)
                        ?? (called.Parameters.Count == 0 && _known.TryGetValue(called.FullName, out Value? returned) ? returned : Value.Unknown));
                return;
            }
            case Code.Calli:
            {
                var site = (CallSite)at.Operand;
                for (int i = site.Parameters.Count + (site.HasThis ? 1 : 0); i >= 0; i--)
                    Pop();
                if (!IsVoid(site.ReturnType))
                    stack.Add(Value.Unknown);
                return;
            }
            case Code.Ret:
                if (stack.Count > 0 && method.Parameters.Count == 0)
                    Store(method.FullName, stack[^1]);
                stack.Clear();
                return;
        }

        if (at.OpCode.StackBehaviourPop == StackBehaviour.PopAll)
            stack.Clear();
        else
            for (int i = Pops(at.OpCode.StackBehaviourPop); i > 0; i--)
                Pop();
        if (at.OpCode.StackBehaviourPush != StackBehaviour.Push0)
            stack.Add(Value.Unknown);
    }

    /// <summary>Init-only setters return a void with a modifier.</summary>
    private static bool IsVoid(TypeReference type) => type is IModifierType m ? IsVoid(m.ElementType) : type.MetadataType == MetadataType.Void;

    private static int Local(Instruction at) => at.OpCode.Code switch
    {
        Code.Ldloc_0 or Code.Stloc_0 => 0,
        Code.Ldloc_1 or Code.Stloc_1 => 1,
        Code.Ldloc_2 or Code.Stloc_2 => 2,
        Code.Ldloc_3 or Code.Stloc_3 => 3,
        _ => ((VariableReference)at.Operand).Index,
    };

    private static int Pops(StackBehaviour behaviour) => behaviour switch
    {
        StackBehaviour.Pop0 => 0,
        StackBehaviour.Pop1 or StackBehaviour.Popi or StackBehaviour.Popref => 1,
        StackBehaviour.Popi_popi_popi or (>= StackBehaviour.Popref_popi_popi and <= StackBehaviour.Popref_popi_popref) => 3,
        _ => 2,
    };

    private Value Field(FieldReference field)
    {
        // The compiler keeps delegates it made in fields like <>O.<0>__Prefix and <>c.<>9__0_0.
        if (field.DeclaringType.Name == "<>O" || field.Name.StartsWith("<>9__", StringComparison.Ordinal))
            return Value.NotSet;
        if (field.FullName == "System.Type[] System.Type::EmptyTypes")
            return new ArrayValue(-1, []);
        return _known.TryGetValue(field.FullName, out Value? value) ? value : new UnknownValue($"the field {field.Name}");
    }

    private static Value Token(object operand) => operand switch
    {
        MethodReference m => KnownCalls.MethodOf(m),
        TypeReference { ContainsGenericParameter: true } => Value.Unknown,
        TypeReference t => new TypeValue(TypeNames.Of(t), TypeNames.AssemblyOf(t)),
        _ => Value.Unknown,
    };
}
