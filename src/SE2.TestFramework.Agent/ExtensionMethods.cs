using System.Reflection;
using System.Text.Json;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Agent;

/// <summary>
/// Finds [TestRpc] methods in loaded plugins and turns them into RPC handlers. The attribute is matched
/// by name, not by type, so plugins never depend on the agent (or on its copy of the attribute DLL).
/// Plain .NET: the caller supplies how to run code on each game thread.
/// </summary>
public static class ExtensionMethods
{
    public const string AttributeName = "SE2.TestFramework.Extensibility.TestRpcAttribute";

    /// <summary>Same order as SE2.TestFramework.Extensibility.TestThread.</summary>
    public enum RunOn { ServerTick, ClientTick, Engine, Any }

    public sealed record Found(string Name, MethodInfo Method, RunOn Thread);

    /// <summary>Runs the call on the given thread and returns its result.</summary>
    public delegate Task<object?> Runner(RunOn thread, Func<object?> call);

    /// <summary>Fields too: plugin state is often a struct or class with public fields.</summary>
    private static readonly JsonSerializerOptions ResultOptions = new(Json.Options) { IncludeFields = true };

    public static List<Found> Discover(Assembly assembly, Func<string, bool> taken, List<string> problems)
    {
        var found = new List<Found>();
        Type[] types;
        try { types = assembly.GetTypes(); }
        catch (ReflectionTypeLoadException ex)
        {
            types = ex.Types.OfType<Type>().ToArray();
            problems.Add($"Some types could not be loaded: {ex.LoaderExceptions.FirstOrDefault(e => e != null)?.Message}");
        }

        foreach (var type in types)
        {
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                CustomAttributeData? attr;
                try { attr = method.GetCustomAttributesData().FirstOrDefault(a => a.AttributeType.FullName == AttributeName); }
                catch (Exception) { continue; } // an attribute whose assembly is missing; not ours
                if (attr == null)
                    continue;

                string where = $"{type.FullName}.{method.Name}";
                string? name = attr.ConstructorArguments.Count > 0 ? attr.ConstructorArguments[0].Value as string : null;
                int thread = attr.NamedArguments.FirstOrDefault(n => n.MemberName == "Thread").TypedValue.Value is { } v ? Convert.ToInt32(v) : 0;
                string? problem =
                    string.IsNullOrWhiteSpace(name) || !name.Contains('.') ? "its name must contain a dot, like myplugin.getState"
                    : !method.IsStatic ? "it must be static"
                    : method.ContainsGenericParameters ? "it must not be generic"
                    : method.GetParameters().Any(p => p.ParameterType.IsByRef) ? "ref/out parameters are not supported"
                    : !Enum.IsDefined(typeof(RunOn), thread) ? $"unknown thread {thread}"
                    : taken(name) || found.Any(f => f.Name == name) ? "another method already has that name"
                    : null;
                if (problem != null)
                    problems.Add($"[TestRpc(\"{name}\")] {where}: {problem}.");
                else
                    found.Add(new Found(name!, method, (RunOn)thread));
            }
        }
        return found;
    }

    public static RpcServer.Handler CreateHandler(Found f, Runner run)
    {
        var parameters = f.Method.GetParameters();
        return async (req, _) =>
        {
            object?[] args = BindArguments(f, parameters, req.Params);
            object? result = await run(f.Thread, () =>
            {
                object? r = Invoke(f, args);
                // Serialize on the same thread, so the state read is consistent.
                return r is Task ? r : ToJson(f, r);
            }).ConfigureAwait(false);
            if (result is not Task task)
                return result;

            try { await task.ConfigureAwait(false); }
            catch (Exception ex) { throw Failed(f, ex); }
            var type = task.GetType();
            bool hasResult = f.Method.ReturnType.IsGenericType;
            return hasResult ? ToJson(f, type.GetProperty("Result")!.GetValue(task)) : null;
        };
    }

    private static object? Invoke(Found f, object?[] args)
    {
        try { return f.Method.Invoke(null, args); }
        catch (TargetInvocationException ex) { throw Failed(f, ex.InnerException ?? ex); }
    }

    private static RpcException Failed(Found f, Exception ex) =>
        ex as RpcException ?? new RpcException(ErrorCodes.PluginMethodFailed, $"{f.Name} threw {ex}");

    private static object? ToJson(Found f, object? value)
    {
        if (value == null)
            return null;
        try { return JsonSerializer.SerializeToElement(value, value.GetType(), ResultOptions); }
        catch (Exception ex)
        {
            throw new RpcException(ErrorCodes.PluginMethodFailed,
                $"{f.Name} returned a {value.GetType().Name} that can't be turned into JSON ({ex.Message}). Return plain data instead of game objects.");
        }
    }

    private static object?[] BindArguments(Found f, ParameterInfo[] parameters, JsonElement? json)
    {
        var given = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        if (json is { } j && j.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
        {
            if (j.ValueKind != JsonValueKind.Object)
                throw new RpcException(ErrorCodes.InvalidParams, $"{f.Name}: params must be an object with named values.");
            foreach (var p in j.EnumerateObject())
                given[p.Name] = p.Value;
        }

        var args = new object?[parameters.Length];
        for (int i = 0; i < parameters.Length; i++)
        {
            var p = parameters[i];
            if (given.Remove(p.Name!, out var value))
            {
                try { args[i] = value.Deserialize(p.ParameterType, ResultOptions); }
                catch (Exception ex) when (ex is JsonException or NotSupportedException)
                {
                    throw new RpcException(ErrorCodes.InvalidParams, $"{f.Name}: '{p.Name}' is not a valid {p.ParameterType.Name}: {ex.Message}");
                }
            }
            else if (p.HasDefaultValue)
                args[i] = p.DefaultValue;
            else
                throw new RpcException(ErrorCodes.InvalidParams, $"{f.Name} needs '{p.Name}' ({p.ParameterType.Name}).");
        }
        if (given.Count > 0)
            throw new RpcException(ErrorCodes.InvalidParams, $"{f.Name} has no parameter '{given.Keys.First()}'. It takes: {(parameters.Length == 0 ? "nothing" : string.Join(", ", parameters.Select(p => p.Name)))}.");
        return args;
    }
}
