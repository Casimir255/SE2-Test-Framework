using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using ModelContextProtocol.Server;
using SE2.TestFramework.Client;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Mcp.Tools;

/// <summary>Events, logs, errors and the plugins under test.</summary>
internal sealed class LogTools(GameSession game)
{
    /// <summary>The agent's own methods. plugin_call must not be a way around the other tools' limits.</summary>
    private static readonly HashSet<string> BuiltIn = new(
        typeof(Methods).GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (string)f.GetRawConstantValue()!), StringComparer.OrdinalIgnoreCase);

    [McpServerTool(Name = "mark", Destructive = false)]
    [Description("Marks this moment in the logs and in the events. Pass logMark or eventMark as since later, to get only what came after.")]
    public async Task<string> Mark([Description("Text to write to the log with it")] string? label = null, CancellationToken ct = default)
    {
        using var client = game.Connect();
        LogMark log = await client.MarkAsync(label, ct);
        EventMark? events = null;
        string? note = null;
        // The log mark is useful without events too.
        try { events = await client.MarkEventsAsync(ct); }
        catch (Se2RpcException ex) when (ex.Code is ErrorCodes.FeatureUnavailable or ErrorCodes.NoWorldLoaded) { note = $"No event mark: {ex.Message}"; }
        return Reply.Json(new { LogMark = log.Mark, EventMark = events?.Mark, log.Time, Note = note });
    }

    [McpServerTool(Name = "errors_get", ReadOnly = true)]
    [Description("Exceptions, failed assertions and error lines in the game's logs, oldest first.")]
    public async Task<string> Errors(
        [Description("Only after this logMark (default: all)")] long since = 0,
        [Description("Also exceptions a tested plugin threw and maybe caught")] bool includeThrown = false,
        [Description("Most errors (default 20)")] int limit = 20,
        CancellationToken ct = default)
    {
        Args.Limited(limit);
        using var client = game.Connect();
        ErrorsSinceResult r = await client.GetErrorsAsync(since, includeThrown, ct);
        if (r.Errors.Count <= limit)
            return Reply.Json(r);
        List<ErrorEntry> shown = [.. r.Errors.Take(limit)];
        return Reply.Json(r with { Errors = shown }, $"Showing the first {limit} of {r.Errors.Count}. For the next ones pass since: {shown[^1].Seq}.");
    }

    [McpServerTool(Name = "log_read", ReadOnly = true)]
    [Description("The newest log lines of the game, the agent and plugins.")]
    public async Task<string> Log(
        [Description("Only after this logMark")] long? since = null,
        [Description("Only lines with this text")] string? contains = null,
        [Description("game, agent, plugin (all of them) or plugin:<name>")] string? source = null,
        [Description("Most lines (default 50)")] int limit = 50,
        CancellationToken ct = default)
    {
        var read = new LogReadParams { Since = since, Contains = contains, Source = source, Limit = Args.Limited(limit) };
        using var client = game.Connect();
        LogReadResult r = await client.ReadLogAsync(read, ct);
        return Reply.Json(r, r.Entries.Count >= limit ? $"Showing the newest {limit}, there may be older ones. Raise limit or narrow the search." : null);
    }

    [McpServerTool(Name = "events_read", ReadOnly = true)]
    [Description("What happened in the world, newest last: entities added or removed, blocks damaged or destroyed, players seated or unseated.")]
    public async Task<string> Events(
        [Description("entity.added, entity.removed, block.damaged, block.destroyed, player.seated, player.unseated, or only entity, block or player")] string? type = null,
        [Description("Selector of the entity, block, player, seat or grid")] string? entity = null,
        [Description("Only after this eventMark")] long? since = null,
        [Description(Args.Limit)] int limit = 50,
        CancellationToken ct = default)
    {
        var read = new EventsReadParams { Type = type, Entity = Args.OptionalSelector(entity), Since = since, Limit = Args.Limited(limit) };
        using var client = game.Connect();
        EventsReadResult r = await client.ReadEventsAsync(read, ct);
        return Reply.Json(r, Reply.More(r.Events.Count, r.TotalMatched));
    }

    [McpServerTool(Name = "events_wait", ReadOnly = true)]
    [Description("Waits for the first matching event, also one that already happened after since. An error if none comes in time.")]
    public async Task<string> WaitForEvent(
        [Description("Like events_read")] string type,
        [Description("Like events_read")] string? entity = null,
        [Description("Only after this eventMark (default: from now on). Mark before causing the event")] long? since = null,
        [Description("How long to wait (default 10, at most 600)")] double timeoutSeconds = 10,
        CancellationToken ct = default)
    {
        var wait = new EventsWaitParams { Type = type, Entity = Args.OptionalSelector(entity), Since = since, TimeoutMs = Args.Milliseconds(timeoutSeconds, "timeoutSeconds") };
        using var client = game.Connect();
        return Reply.Json(await client.WaitForEventAsync(wait, ct));
    }

    [McpServerTool(Name = "plugins_list", ReadOnly = true)]
    [Description("Plugins the game was started with, whether they loaded, and their test methods for plugin_call.")]
    public async Task<string> Plugins(CancellationToken ct)
    {
        using var client = game.Connect();
        return Reply.Json(await client.ListPluginsAsync(ct));
    }

    [McpServerTool(Name = "plugin_patches", ReadOnly = true)]
    [Description("Game methods patched with Harmony, by which plugin, and conflicts: methods that two or more plugins patch. Conflicts come first.")]
    public async Task<string> Patches(
        [Description("Only methods patched by this plugin (part of its name)")] string? plugin = null,
        [Description("Only conflicts")] bool conflictsOnly = false,
        [Description(Args.Limit)] int limit = 50,
        CancellationToken ct = default)
    {
        Args.Limited(limit);
        using var client = game.Connect();
        PatchesResult r = await client.ListPatchesAsync(new PatchesParams { Plugin = plugin, ConflictsOnly = conflictsOnly }, ct);
        return Reply.Json(r with { Methods = [.. r.Methods.Take(limit)] }, Reply.More(Math.Min(limit, r.Methods.Count), r.Methods.Count));
    }

    [McpServerTool(Name = "plugin_call", Destructive = true)]
    [ChangesWorld]
    [Description("Calls a test method of a plugin. What it does is up to the plugin.")]
    public async Task<string> Call(
        [Description("Method name from plugins_list, e.g. sample.greet")] string method,
        [Description("Its parameters by name, e.g. {\"speed\": 5}")] Dictionary<string, JsonElement>? args = null,
        [Description("How long it may take, 30 (default) to 600")] double timeoutSeconds = 30,
        CancellationToken ct = default)
    {
        method = method.Trim();
        if (BuiltIn.Contains(method))
            throw new ToolException($"{method} is not a plugin's method: use this server's tool for it.");
        if (timeoutSeconds is not (>= 30 and <= 600))
            throw new ToolException("timeoutSeconds must be 30 to 600.");
        using var client = game.Connect();
        JsonElement? result = await client.CallPluginAsync<JsonElement?>(method, args is { Count: > 0 } ? args : null, ct, TimeSpan.FromSeconds(timeoutSeconds));
        return result is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } r ? Reply.Json(r) : "ok";
    }
}
