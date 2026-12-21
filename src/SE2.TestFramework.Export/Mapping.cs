using System.Text.Json;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Export;

/// <summary>The typed client would refuse the call before sending it, so there is nothing to write for it.</summary>
internal sealed class NotSendableException(string message) : Exception(message);

/// <summary>Collects asserts on a result. Paths start at the result: ".Grids".</summary>
internal sealed class Checks(List<string> lines)
{
    private const string R = Statement.Result;

    public void Equal(string? expected, string path)
    {
        if (!string.IsNullOrEmpty(expected))
            lines.Add($"Assert.Equal({Code.Text(expected)}, {R}{path});");
    }

    public void Equal(int expected, string path) => lines.Add($"Assert.Equal({Code.Number(expected)}, {R}{path});");

    /// <summary>For lists: xUnit's analyzers warn about Equal with 0 or 1.</summary>
    public void Count(int count, string path) => lines.Add(count switch
    {
        0 => $"Assert.Empty({R}{path});",
        1 => $"Assert.Single({R}{path});",
        _ => $"Assert.Equal({Code.Number(count)}, {R}{path}.Count);",
    });

    public void Any(bool any, string path) => lines.Add($"Assert.{(any ? "NotEmpty" : "Empty")}({R}{path});");

    public void Is(bool? expected, string path)
    {
        if (expected is { } b)
            lines.Add($"Assert.{(b ? "True" : "False")}({R}{path});");
    }

    public void Near(double value, double tolerance, string path) =>
        lines.Add($"Assert.InRange({R}{path}, {Code.Number(Math.Round(value - tolerance, 3))}, {Code.Number(Math.Round(value + tolerance, 3))});");

    /// <summary>Only when it was that near in the recording too.</summary>
    public void Near(Vec3? target, Vec3? recorded, double distance, string path)
    {
        if (target != null && recorded != null && recorded.DistanceTo(target) <= distance / 2)
            lines.Add($"Assert.InRange({R}{path}.DistanceTo({Code.Vector(target)}), 0, {Code.Number(distance)});");
    }

    public void Line(string line) => lines.Add(line);
}

/// <summary>How one RPC method is written as a call of the typed client.</summary>
internal sealed class Mapping
{
    /// <summary>Name for a variable with the result.</summary>
    public required string Variable { get; init; }
    public required Type Parameters { get; init; }
    /// <summary>It only looks, so asking twice is polling.</summary>
    public required Func<object, bool> Reads { get; init; }
    /// <summary>What it reads may change by itself as time passes.</summary>
    public required bool Timed { get; init; }
    public required Func<object, Writer, string> Call { get; init; }
    public required Func<JsonElement, object?> Result { get; init; }
    /// <summary>Result, parameters.</summary>
    public required Action<object, object, Checks> Check { get; init; }
}

/// <summary>Writes parameters, with ids and marks replaced by what they stand for.</summary>
internal sealed class Writer(Script script, Entities entities)
{
    private readonly Dictionary<long, string> _logMarks = new(), _eventMarks = new();
    private readonly Dictionary<string, string> _blueprints = new();

    /// <summary>Code for the mark of an events.wait that had none.</summary>
    public string? WaitSince { get; set; }

    /// <summary>For what the client checks itself.</summary>
    public static void Require(string? problem)
    {
        if (problem != null)
            throw new NotSendableException(problem);
    }

    /// <summary>For the client's selector arguments, which it parses itself.</summary>
    public string Selector(string text)
    {
        try { EntitySelector.Parse(text); }
        catch (FormatException ex) { throw new NotSendableException(ex.Message); }
        return entities.Selector(text);
    }

    public string New(object value)
    {
        Dictionary<string, string>? block = null;
        if (value is BlockRef { Block: { } id })
            block = entities.Block(id);
        else if (value is InventoryTarget { Entity: { } e } && entities.IsBlock(e))
            block = new(entities.Block(e)) { ["Entity"] = "" };
        bool events = value is EventsReadParams or EventsWaitParams;

        return Code.New(value, (name, v) => block?.GetValueOrDefault(name) ?? (name, v) switch
        {
            (_, BlockRef target) => New(target), // an inventory's
            ("Block", string) when value is GridCreateParams => null, // a type, not a block
            ("Block", string) => "",
            ("Grid" or "Entity" or "Selector" or "Character" or "FromEntity" or "ToEntity", string s) => entities.Selector(s),
            ("Ignore", List<string> all) => $"[{string.Join(", ", all.Select(entities.Selector))}]",
            ("Since", long since) => Since(since, events),
            ("Since", null) when value is EventsWaitParams => WaitSince,
            ("Blueprint", string key) => _blueprints.GetValueOrDefault(key),
            ("Kind", string kind) when value is WaitCondition => Code.Constant(typeof(WaitKinds), kind),
            ("Kind", string kind) when value is ModsCheckParams => Code.Constant(typeof(ModDefinitionKinds), kind),
            ("Type", string type) when events => Code.Constant(typeof(EventTypes), type),
            ("Settings", Dictionary<string, object?> settings) => Settings(settings),
            _ => null,
        });
    }

    private static string Settings(Dictionary<string, object?> settings) =>
        Code.Dictionary(JsonSerializer.SerializeToElement(settings, Json.Options).EnumerateObject(), _ => null);

    public string Since(long mark, bool events)
    {
        if ((events ? _eventMarks : _logMarks).TryGetValue(mark, out string? code))
            return code;
        if (mark != 0)
            script.Pending.Add($"{Script.TodoMark}{Code.Number(mark)} is a mark from the recorded session. Take a new one with {(events ? "MarkEventsAsync" : "MarkAsync")} before what this looks for.");
        return Code.Number(mark);
    }

    /// <summary>For a plugin's own methods. Texts that are known ids are replaced too.</summary>
    public string Value(JsonElement json) => Code.Value(json, entities.Id);

    public void Learn(object result, object parameters, string r)
    {
        entities.Learn(result, parameters, r);
        switch (result)
        {
            case LogMark m: _logMarks[m.Mark] = $"{r}.Mark"; break;
            case LogReadResult m: _logMarks.TryAdd(m.Mark, $"{r}.Mark"); break;
            case ErrorsSinceResult m: _logMarks.TryAdd(m.Mark, $"{r}.Mark"); break;
            case EventMark m: _eventMarks[m.Mark] = $"{r}.Mark"; break;
            case EventsReadResult m: _eventMarks.TryAdd(m.Mark, $"{r}.Mark"); break;
            case GameEvent e: _eventMarks.TryAdd(e.Seq, $"{r}.Seq"); break;
            case BlueprintCreateResult b when b.Key.Length > 0: _blueprints[b.Key] = $"{r}.Key"; break;
        }
    }
}
