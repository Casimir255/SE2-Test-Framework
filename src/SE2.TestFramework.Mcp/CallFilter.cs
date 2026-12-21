using System.Text.Json;
using System.Text.RegularExpressions;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using SE2.TestFramework.Client;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Mcp;

/// <summary>
/// Around every tool call: checks the arguments against the tool's schema, keeps tools from changing a world the user
/// opened, and turns exceptions into tool errors.
/// </summary>
internal static class CallFilter
{
    private static readonly Regex MethodName =
        new($@"(?<![\w.])({string.Join('|', ToolCatalog.ToolOfMethod.Keys.Where(m => m.Contains('.')).Select(Regex.Escape))})(?!\.?\w)");

    private static readonly Regex StackLine = new(@"^\s*(at \S.*\(.*\)( in .*)?|--- End of .*)$");

    public static McpRequestHandler<CallToolRequestParams, CallToolResult> Wrap(GameSession game, McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        async (request, ct) =>
        {
            string tool = request.Params?.Name ?? "";
            try
            {
                if (request.MatchedPrimitive is McpServerTool matched && request.Params != null)
                {
                    CheckArguments(matched.ProtocolTool, request.Params);
                    if (ToolCatalog.ChangesWorld.TryGetValue(tool, out ChangesWorldAttribute? changes) && changes.Applies(request.Params.Arguments!.Keys))
                        await game.CheckMayChangeWorldAsync(tool, ct);
                }
                return await next(request, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is not McpProtocolException)
            {
                string message = Describe(tool, ex);
                Console.Error.WriteLine($"{tool}: {message}");
                return new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = message }] };
            }
        };

    /// <summary>Unknown names are errors too, or a misspelled option would be ignored without a word.</summary>
    private static void CheckArguments(Tool tool, CallToolRequestParams call)
    {
        var known = tool.InputSchema.TryGetProperty("properties", out JsonElement p)
            ? p.EnumerateObject().ToDictionary(x => x.Name, x => x.Value) : [];
        var given = new Dictionary<string, JsonElement>();
        foreach (var (name, value) in call.Arguments ?? new Dictionary<string, JsonElement>())
        {
            if (!known.TryGetValue(name, out JsonElement schema))
                throw new ToolException($"{tool.Name} has no parameter '{name}'. It takes: {(known.Count == 0 ? "nothing" : string.Join(", ", known.Keys))}.");
            if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                continue; // the same as leaving it out
            if (Expected(value, schema) is { } expected)
                throw new ToolException($"{name} must be {expected}.");
            given[name] = value;
        }
        if (tool.InputSchema.TryGetProperty("required", out JsonElement required))
            foreach (string? name in required.EnumerateArray().Select(r => r.GetString()))
                if (!given.ContainsKey(name!))
                    throw new ToolException($"{tool.Name} needs '{name}'.");
        call.Arguments = given;
    }

    /// <summary>What the value should have been, or null when it fits.</summary>
    private static string? Expected(JsonElement value, JsonElement schema)
    {
        if (schema.TryGetProperty("enum", out JsonElement names))
            return names.EnumerateArray().Any(n => JsonElement.DeepEquals(n, value)) ? null
                : $"one of: {string.Join(", ", names.EnumerateArray())}";
        if (!schema.TryGetProperty("type", out JsonElement type) || type.ValueKind != JsonValueKind.String)
            return null;
        return type.GetString() switch
        {
            "string" when value.ValueKind != JsonValueKind.String => "text",
            "number" when value.ValueKind != JsonValueKind.Number => "a number",
            "integer" when value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out _) => "a whole number",
            "boolean" when value.ValueKind is not (JsonValueKind.True or JsonValueKind.False) => "true or false",
            "array" when value.ValueKind != JsonValueKind.Array => "a list",
            "object" when value.ValueKind != JsonValueKind.Object => "a JSON object",
            _ => null,
        };
    }

    internal static string Describe(string tool, Exception ex) => ex switch
    {
        Se2RpcException rpc => Describe(tool, rpc),
        // "(Parameter 'x')" names a parameter of the client library.
        ArgumentException argument => WithToolNames(Regex.Replace(argument.Message, @" \(Parameter '\w+'\)$", "")),
        JsonException => "An argument has the wrong type, or a number is too large: see the tool's parameters.",
        // The client reports these itself, except while it reads a reply.
        OperationCanceledException or HttpRequestException => "The connection to the game broke off during the call. Check game_status.",
        _ => WithoutStack(ex.Message),
    };

    private static string Describe(string tool, Se2RpcException ex)
    {
        // The agent's advice is to pass force. This server doesn't offer that: it is for the user to decide.
        if (tool == "world_unload" && ex.IsPlayersWorld)
            return "This world is the player's own, and unsaved progress would be lost, so this server doesn't unload it. The user can do it with: se2test world unload --force";
        if (tool == "world_mode" && ex.IsPlayersWorld)
            return "This world is the player's own, and its next save would keep the mode, so this server doesn't change it. The user can do it with: se2test world mode <creative|survival> --force";

        string message = WithoutStack(ex.Message).Replace(" (raise --timeout?)", "");
        string? next = ex.IsUnreachable ? "The game may be starting or closing: check game_status." : Next(ex.Code, tool);
        message = WithToolNames(message);
        return next == null ? message : $"{message} {next}";
    }

    private static string? Next(int code, string tool) => code switch
    {
        ErrorCodes.NoWorldLoaded => "Load one with world_load.",
        ErrorCodes.WorldChanged => "game_status shows which world is open.",
        ErrorCodes.FeatureUnavailable => "game_status lists what is off in this game build.",
        ErrorCodes.EngineTimeout when tool == "events_wait" => "events_read shows what did happen. While paused, nothing does.",
        ErrorCodes.EngineTimeout => "The game may be loading, paused or busy: check game_status and sim.",
        ErrorCodes.Unauthorized => "The game may have just restarted: try again.",
        ErrorCodes.NotFound when tool is "world_load" or "record" or "record_export" => null, // not about ids
        ErrorCodes.NotFound => "Ids change each time a world loads: look it up again.",
        ErrorCodes.PluginMethodFailed => "errors_get and log_read may show more.",
        ErrorCodes.MethodNotFound when tool == "plugin_call" => "plugins_list shows the methods there are.",
        ErrorCodes.MethodNotFound => "The agent in the game is older than this server: the game has to be started again with game_launch.",
        _ => null,
    };

    /// <summary>The agent and the client name methods, but the model only knows tools.</summary>
    private static string WithToolNames(string message) => MethodName.Replace(message, m => ToolCatalog.ToolOfMethod[m.Value]);

    /// <summary>A plugin's exception comes with its stack trace.</summary>
    private static string WithoutStack(string message) =>
        string.Join('\n', message.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => !StackLine.IsMatch(l)));
}
