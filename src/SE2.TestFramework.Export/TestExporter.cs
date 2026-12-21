using System.Globalization;
using System.Text;
using System.Text.Json;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Export;

/// <summary><paramref name="Todos"/>: places in the code where a person has to look.</summary>
public sealed record ExportResult(string Code, string ClassName, int Calls, int Todos);

/// <summary>Turns a recording into an xUnit test against SE2.TestFramework.Sdk, one statement per call.</summary>
public sealed class TestExporter
{
    /// <summary>A pause this long before a query may have been a wait for something.</summary>
    private const double GapMs = 2000;
    /// <summary>m/s. As good as standing still.</summary>
    private const double SlowSpeed = 0.5;

    /// <summary>They work in the main menu, so they don't tell that a world was loaded.</summary>
    private static readonly string[] NeedNoWorld =
        [Methods.Ping, Methods.WorldState, Methods.WorldList, Methods.ModsList, Methods.BlueprintsList, Methods.PluginsList, Methods.PluginsPatches,
         Methods.LogMark, Methods.LogRead, Methods.ErrorsSince, Methods.EventsMark];

    /// <summary>A null where a value has to be is an error here, not later.</summary>
    internal static readonly JsonSerializerOptions Reading = new(Protocol.Json.Options) { RespectNullableAnnotations = true };

    /// <summary>They neither change the world nor ask about it: marks, pictures and waits.</summary>
    private static readonly string[] Neutral =
        [Methods.LogMark, Methods.EventsMark, Methods.SimPause, Methods.SimResume, Methods.Screenshot, Methods.WaitUntil, Methods.EventsWait];

    private readonly Script _script = new();
    private readonly Writer _writer;
    private readonly Entities _entities;
    private readonly HashSet<string> _plugins = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Folders of the mods the world was loaded with.</summary>
    private readonly List<string> _mods = new();
    /// <summary>Every mod that some result tells about.</summary>
    private List<ModInfo> _knownMods = new();
    /// <summary>The last known speed of each entity, in m/s.</summary>
    private readonly Dictionary<string, double> _speeds = new();
    private string? _scenario;
    private bool _worldSeen, _paused, _pluginCalled;
    /// <summary>Something was changed, and nothing asked or waited since.</summary>
    private bool _changed;
    /// <summary>When the last call ended.</summary>
    private double _lastEnd;

    private TestExporter()
    {
        _entities = new Entities(_script);
        _writer = new Writer(_script, _entities);
    }

    /// <summary>A FormatException for a class name that can't be used, or a recording from another version.</summary>
    public static ExportResult ToXunit(Recording recording, string? className = null)
    {
        if (recording.Format != Recording.CurrentFormat)
            throw new FormatException($"The recording has format {recording.Format}, but only format {Recording.CurrentFormat} can be read.");
        string name = className == null ? DefaultName(recording.Name) : CheckName(className);
        var exporter = new TestExporter();
        exporter.Write(recording);
        var (body, todos) = exporter._script.Render("        ");
        return new ExportResult(exporter.File(recording, name, body), name, recording.Calls.Count, todos);
    }

    // ---- the file ----

    /// <summary>The name in words: "fly the ship" gives FlyTheShipTests.</summary>
    internal static string DefaultName(string recording)
    {
        var b = new StringBuilder();
        bool upper = true;
        foreach (char c in recording)
        {
            if (char.IsAsciiLetterOrDigit(c))
                b.Append(upper ? char.ToUpperInvariant(c) : c);
            upper = !char.IsAsciiLetterOrDigit(c);
        }
        string words = b.Length > 60 ? b.ToString(0, 60) : b.ToString();
        return (words.Length == 0 ? "RecordedSession" : char.IsAsciiDigit(words[0]) ? "Recorded" : "") + words + "Tests";
    }

    private static string CheckName(string name)
    {
        if (!Code.IsName(name) || Code.IsKeyword(name))
            throw new FormatException($"'{Code.Comment(name, 60)}' can't be the class name: use letters, digits and _, no digit first, and no C# keyword.");
        // Inside its own namespace the class would hide the type the code means.
        string[] used = ["Assert", "Collection", "CollectionDefinition", "CollectionAttribute", "CollectionDefinitionAttribute", "Dictionary", "Fact", "FactAttribute", "Game",
            "ICollectionFixture", "ITestOutputHelper", "JsonDocument", "JsonElement", "RecordedTests", "Se2Client", "Se2GameFixture", "Se2GameOptions", "Se2RpcException", "Se2Test", "Task"];
        return used.Contains(name) || typeof(Methods).Assembly.GetTypes().Any(t => t.Name == name)
            ? throw new FormatException($"'{name}' can't be the class name: the test itself uses a type with that name.") : name;
    }

    private string File(Recording r, string name, string body)
    {
        var options = new List<string>();
        if (_scenario != null)
            options.Add($"Scenario = {Code.Text(_scenario)}");
        if (_mods.Count > 0)
            options.Add($"Mods = {{ {string.Join(", ", _mods.Select(Code.Text))} }}");
        if (_plugins.Count > 0)
            options.Add($"Plugins = {{ {string.Join(", ", _plugins.Select(Code.Text))} }}");
        string todo = _pluginCalled && _plugins.Count == 0
            ? $"    // {Script.TodoMark}the recording calls a plugin's methods. Add its DLL here: Plugins = {{ \"...\" }}\n" : "";
        return $$"""
            // Made by se2test from the recording "{{Code.Comment(r.Name)}}" of {{r.StartedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}}, {{r.Calls.Count}} calls.
            // Read it before you rely on it: look for TODO, and keep only the asserts that matter.
            #nullable enable
            using System.Collections.Generic;
            using System.Text.Json;
            using System.Threading.Tasks;
            using SE2.TestFramework.Client;
            using SE2.TestFramework.Protocol;
            using SE2.TestFramework.Sdk;
            using Xunit;
            using Xunit.Abstractions;

            namespace RecordedTests;

            // This starts the game. If your project already has a fixture and a collection, use those and delete these two.
            public sealed class {{name}}Game : Se2GameFixture
            {
            {{todo}}    protected override Se2GameOptions Options => {{(options.Count == 0 ? "new()" : $"new() {{ {string.Join(", ", options)} }}")}};
            }

            [CollectionDefinition("{{name}}", DisableParallelization = true)]
            public sealed class {{name}}Collection : ICollectionFixture<{{name}}Game>;

            [Collection("{{name}}")]
            public sealed class {{name}}({{name}}Game game, ITestOutputHelper output) : Se2Test(game, output)
            {
                [Fact]
                public async Task Recorded_session()
                {
            {{body}}    }
            }

            """.ReplaceLineEndings("\n");
    }

    // ---- the calls, in order ----

    /// <summary>
    /// A call that went on while others came in. With <paramref name="Task"/> it is started where it came in and awaited
    /// where it ended; without, it is only made there. <paramref name="Since"/> is code for an event mark.
    /// </summary>
    private sealed record Running(RecordedCall Call, Variable? Task, string? Since);

    private void Write(Recording r)
    {
        List<RecordedCall> calls = [.. r.Calls.Where(c => !RecordRules.Own.Contains(c.Method)).OrderBy(c => c.Seq)];
        // Also from later calls: the list is often asked for once the world is there.
        _knownMods = [.. calls.SelectMany(ModsIn)];
        var running = new List<Running>();
        for (int i = 0; i < calls.Count; i++)
        {
            RecordedCall call = calls[i];
            // Without a world change before it, it was in a world that the recording doesn't name.
            _worldSeen |= !IsWorldChange(call.Method) && !NeedNoWorld.Contains(call.Method) && call.Error?.Code != ErrorCodes.NoWorldLoaded;
            foreach (Running done in running.Where(x => End(x.Call) <= call.AtMs).OrderBy(x => End(x.Call)).ToList())
            {
                Finish(done);
                running.Remove(done);
            }
            if (i + 1 < calls.Count && End(call) > calls[i + 1].AtMs && MayOverlap(call.Method) && call.Error?.Code != ErrorCodes.NoWorldLoaded)
            {
                if (Begin(call, calls[i + 1]) is { } started)
                    running.Add(started);
                continue;
            }
            // The same question again and again is polling. Only the last answer counts.
            int last = i;
            if (IsRead(call))
                while (last + 1 < calls.Count && SameCall(call, calls[last + 1]) && running.TrueForAll(x => End(x.Call) > calls[last + 1].AtMs))
                    last++;
            One(calls[i..(last + 1)]);
            i = last;
        }
        foreach (Running done in running.OrderBy(x => End(x.Call)))
            Finish(done);
        if (_paused)
            _script.Pending.Add($"{Script.TodoMark}the game is still paused here, and other tests share it: add await Game.ResumeAsync().");
        if (r.Dropped > 0)
            _script.Pending.Add($"{Script.TodoMark}the recording was full. {r.Dropped} more calls are missing here.");
    }

    private static double End(RecordedCall c) => c.DurationMs is { } d ? c.AtMs + d : double.MaxValue;

    /// <summary>Calls that can wait for something other calls do. For the rest the order is enough.</summary>
    private static bool MayOverlap(string method) =>
        method is Methods.ShipControl or Methods.WaitUntil or Methods.EventsWait || (!Mappings.All.ContainsKey(method) && !IsWorldChange(method));

    private static bool IsWorldChange(string method) => method is Methods.WorldLoad or Methods.WorldCreate or Methods.WorldUnload;

    private static bool IsRead(RecordedCall c) =>
        !c.ParamsCut && !Neutral.Contains(c.Method) && Mappings.All.TryGetValue(c.Method, out Mapping? m) && Parameters(m, c) is { } p && m.Reads(p);

    private static bool SameCall(RecordedCall a, RecordedCall b) =>
        a.Method == b.Method && !b.ParamsCut && (a.Params?.GetRawText() ?? "") == (b.Params?.GetRawText() ?? "");

    private static object? Parameters(Mapping m, RecordedCall c)
    {
        if (c.Params is not { ValueKind: not JsonValueKind.Null } json)
            return Activator.CreateInstance(m.Parameters);
        try { return json.Deserialize(m.Parameters, Reading); }
        catch (JsonException) { return null; }
    }

    private static object? Result(Mapping m, RecordedCall c)
    {
        if (c.Result is not { ValueKind: not JsonValueKind.Null } json)
            return null;
        try { return m.Result(json); }
        catch (JsonException) { return null; }
    }

    // ---- calls that overlap others ----

    private Running? Begin(RecordedCall call, RecordedCall next)
    {
        // Its condition is as true after what caused it.
        if (call.Method == Methods.WaitUntil)
            return new Running(call, null, null);
        if (call.Method == Methods.EventsWait)
        {
            if (Parameters(Mappings.All[call.Method], call) is not EventsWaitParams { Since: null })
                return new Running(call, null, null);
            // Without a mark it waits from its own start. So take a mark here, and wait after what causes the event.
            Variable mark = _script.NewVariable(Mappings.All[Methods.EventsMark].Variable);
            _script.Add(new Statement { Call = "Game.MarkEventsAsync()", Variable = mark });
            return new Running(call, null, $"{mark.Token}.Mark");
        }
        if (CallCode(call) is not { } code)
            return null;
        if (next.Method == Methods.SimStep)
            _script.Pending.Add($"{Script.TodoMark}the next call may get to the game before this one. For a ship, first wait until GetShipAsync shows Control.");
        Variable task = _script.NewVariable("running");
        _script.Add(new Statement { Call = call.Error == null ? code : Throws(code), Start = true, Variable = task });
        _changed = true;
        return new Running(call, task, null);
    }

    private void Finish(Running r)
    {
        if (r.Task != null)
        {
            Answer(r.Call, r.Task.Token, started: true);
            Ended(r.Call);
            return;
        }
        _writer.WaitSince = r.Since;
        One([r.Call]);
        _writer.WaitSince = null;
    }

    private void Ended(RecordedCall call) => _lastEnd = Math.Max(_lastEnd, call.AtMs + (call.DurationMs ?? 0));

    // ---- one call ----

    /// <summary>One call, or the same query several times in a row.</summary>
    private void One(List<RecordedCall> same)
    {
        RecordedCall call = same[^1];
        if (IsWorldChange(call.Method))
        {
            WorldChange(call);
            Ended(call);
            return;
        }
        if (call.Error?.Code == ErrorCodes.NoWorldLoaded)
        {
            _script.Comment($"Left out: {Code.Comment(call.Method)} failed because no world was loaded. In a test one always is.");
            Ended(call);
            return;
        }
        Wait(same);
        if (CallCode(call) is { } code)
            Answer(call, code, started: false);
        if (IsRead(call) || call.Method is Methods.WaitUntil or Methods.EventsWait)
            _changed = false;
        else if (!Neutral.Contains(call.Method))
            _changed = true;
        Ended(call);
    }

    /// <summary>The call without await. Null: it was left out, and a comment says why.</summary>
    private string? CallCode(RecordedCall call)
    {
        if (call.ParamsCut)
            return LeftOut($"{Script.TodoMark}{Code.Comment(call.Method)} is left out: its parameters were too large to record.");
        if (!Mappings.All.TryGetValue(call.Method, out Mapping? m))
            return PluginCall(call);
        string parameters = call.Params is { } given ? Code.Comment(Json(given)) : "";
        if (Parameters(m, call) is not { } p)
            return LeftOut($"Left out: {call.Method} {parameters}. These parameters don't fit the typed client.");
        try { return m.Call(p, _writer); }
        catch (NotSendableException ex)
        {
            return LeftOut($"Left out: {call.Method} {parameters}. The typed client refuses it: {Code.Comment(ex.Message)}");
        }
    }

    private string? LeftOut(string comment)
    {
        _script.Pending.Clear();
        _script.Comment(comment);
        return null;
    }

    private string PluginCall(RecordedCall call)
    {
        _pluginCalled = true;
        // Without a result there is nothing to read.
        string type = call.Error == null && call.Result is { ValueKind: not JsonValueKind.Null } ? "<JsonElement>" : "";
        string parameters = call.Params is { ValueKind: not JsonValueKind.Null } p ? $", {_writer.Value(p)}" : "";
        return $"Game.CallPluginAsync{type}({Code.Text(call.Method)}{parameters})";
    }

    /// <summary>On one line. A saved recording is indented.</summary>
    private static string Json(JsonElement json) => JsonSerializer.Serialize(json, Protocol.Json.Options);

    private static string Throws(string code) => $"Assert.ThrowsAsync<Se2RpcException>(() => {code})";

    /// <summary>The awaited call, its asserts, and what its result tells about later calls.</summary>
    private void Answer(RecordedCall call, string code, bool started)
    {
        if (call.Error is { } error)
        {
            var failed = new Statement { Call = started ? code : Throws(code), Variable = _script.NewVariable("error"), Named = true };
            failed.Checks.Add($"Assert.Equal({Code.Constant(typeof(ErrorCodes), error.Code)}, {Statement.Result}.Code);");
            _script.Pending.Add($"Failed with: {Code.Comment(error.Message)}");
            _script.Add(failed);
            return;
        }
        if (call.DurationMs == null)
            _script.Pending.Add("This had not finished when the recording ended.");
        if (call.ResultCut)
            _script.Pending.Add("The result was too large to record, so there are no asserts.");

        if (!Mappings.All.TryGetValue(call.Method, out Mapping? m))
        {
            var plugin = new Statement { Call = code, Variable = _script.NewVariable("result") };
            if (call.Result is { ValueKind: not JsonValueKind.Null } json)
            {
                _script.Pending.Add($"Returned: {Code.Comment(Json(json))}");
                PluginChecks(json, plugin.Checks);
            }
            _script.Add(plugin);
            return;
        }

        var s = new Statement { Call = code, Variable = _script.NewVariable(m.Variable) };
        object parameters = Parameters(m, call)!;
        object? result = Result(m, call);
        if (result != null)
            m.Check(result, parameters, new Checks(s.Checks));
        if (result is ErrorsSinceResult { Errors.Count: > 0 })
            _script.Pending.Add("The game logged errors. Se2Test fails for those too: override IsExpected to accept them.");
        _script.Add(s);
        if (result == null)
            return;
        _writer.Learn(result, parameters, s.Variable.Token);
        Remember(result);
    }

    /// <summary>Only yes or no: numbers and texts may be ids or times. The comment shows them.</summary>
    private static void PluginChecks(JsonElement json, List<string> checks)
    {
        if (json.ValueKind != JsonValueKind.Object)
            return;
        foreach (JsonProperty p in json.EnumerateObject().DistinctBy(p => p.Name).Where(p => p.Value.ValueKind is JsonValueKind.True or JsonValueKind.False).Take(3))
            checks.Add($"Assert.{(p.Value.GetBoolean() ? "True" : "False")}({Statement.Result}.GetProperty({Code.Text(p.Name)}).GetBoolean());");
    }

    private void Remember(object result)
    {
        if (result is SimState sim)
            _paused = sim.Paused;
        if (result is List<PluginInfo> plugins)
            _plugins.UnionWith(plugins.Where(p => p.Loaded && !Mappings.IsAgent(p) && Path.IsPathFullyQualified(p.Path)).Select(p => p.Path));
        if (Motion(result) is var (id, speed))
            _speeds[id] = speed;
    }

    // ---- worlds ----

    private void WorldChange(RecordedCall call)
    {
        if (call.Error is { } error)
        {
            _script.Comment($"Left out: {call.Method} failed: {Code.Comment(error.Message)}");
            return;
        }
        string start = "";
        string? mode = null;
        List<string>? mods = null;
        if (call.Method == Methods.WorldCreate && ParametersOf<WorldCreateParams>(call) is { } create)
            (start, mode, mods) = (create.Scenario, create.Mode, create.Mods);
        else if (call.Method == Methods.WorldLoad && ParametersOf<WorldLoadParams>(call) is { } load)
            (start, mode, mods) = (load.Save, load.Mode, load.Mods);

        string world = $"\"{Code.Comment(start)}\"";
        _script.Comment(call.Method == Methods.WorldUnload ? "Left out: world.unload. The fixture closes the game, and never saves."
            : _worldSeen ? $"{Script.TodoMark}{call.Method} {world} is left out. A fixture has one world: make the rest a test of its own."
            : call.Method == Methods.WorldLoad ? $"{Script.TodoMark}world.load {world} is left out. The fixture starts in a new world from a scenario, without what is in that save."
            : $"Left out: world.create with the scenario {world}. The fixture starts that scenario.");

        if (!_worldSeen)
        {
            if (call.Method == Methods.WorldCreate && start.Length > 0)
                _scenario = start;
            if (mods != null)
                Mods(mods);
            if (mode != null && WorldModes.Validate(mode) == null)
                _script.Add(new Statement { Call = $"Game.WorldModeAsync({Code.Constant(typeof(WorldModes), mode.ToLowerInvariant())})" });
        }
        _worldSeen |= call.Method != Methods.WorldUnload;
        _entities.Clear();
        _speeds.Clear();
        _paused = _changed = false;
    }

    /// <summary>The fixture takes folders, the call had ids or names.</summary>
    private void Mods(List<string> wanted)
    {
        if (wanted.Count == 0)
            _script.Comment($"{Script.TodoMark}the world was started without mods. The fixture starts it with the scenario's own.");
        var missing = new List<string>();
        foreach (string mod in wanted)
        {
            if (FolderOf(mod) is not { } folder)
                missing.Add(mod);
            else if (!_mods.Contains(folder, StringComparer.OrdinalIgnoreCase))
                _mods.Add(folder);
        }
        if (missing.Count > 0)
            _script.Comment($"{Script.TodoMark}the world was started with mods whose folder the recording doesn't tell: {Code.Comment(string.Join(", ", missing))}. "
                + "Add to the fixture's options: Mods = { @\"...\" }, with the folder that has the mod's .vrgproj file.");
    }

    /// <summary>The mod the agent would pick for that text, if it is a local one whose folder is known.</summary>
    private string? FolderOf(string text)
    {
        string wanted = text.Trim();
        IEnumerable<ModInfo> from = _knownMods;
        foreach (string source in new[] { ContentSources.Local, ContentSources.Workshop })
            if (wanted.StartsWith(source + ":", StringComparison.OrdinalIgnoreCase))
            {
                wanted = wanted[(source.Length + 1)..].Trim();
                from = from.Where(m => m.Source == source).ToList();
                break;
            }
        bool Same(string? a) => wanted.Equals(a, StringComparison.OrdinalIgnoreCase);
        var found = from.Where(m => Same(m.Id) || Same(m.WorkshopId)).ToList();
        if (found.Count == 0)
            found = from.Where(m => Same(m.Name)).ToList();
        // The same mod can be in several results, and not every one has its folder.
        return found.Select(m => (m.Id, m.Source)).Distinct().Count() == 1 && found[0].Source == ContentSources.Local
            ? found.Select(m => m.Path).FirstOrDefault(p => p != null && Path.IsPathFullyQualified(p)) : null;
    }

    private static IEnumerable<ModInfo> ModsIn(RecordedCall call)
    {
        try
        {
            if (call.Result is not { ValueKind: JsonValueKind.Object } json)
                return [];
            if (call.Method == Methods.ModsList && json.Deserialize<ModsListResult>(Reading) is { } list)
                return [.. list.Available, .. list.Unavailable ?? [], .. list.Active ?? []];
            return call.Method is Methods.WorldState or Methods.WorldLoad or Methods.WorldCreate ? json.Deserialize<WorldStateResult>(Reading)?.Mods ?? [] : [];
        }
        catch (JsonException) { return []; }
    }

    private static T? ParametersOf<T>(RecordedCall call) where T : class
    {
        try { return call.Params?.Deserialize<T>(Reading); }
        catch (JsonException) { return null; }
    }

    // ---- waiting ----

    /// <summary>What a person waited for, by asking again or by letting time pass, as a wait for the condition. Never a sleep.</summary>
    private void Wait(List<RecordedCall> same)
    {
        RecordedCall first = same[0], last = same[^1];
        if (!IsRead(last))
            return;
        Mapping m = Mappings.All[last.Method];
        double gap = first.AtMs - _lastEnd;
        bool polled = same.Count > 1;
        if (!polled && !(m.Timed && gap > GapMs && !_paused))
            return;

        object? before = polled ? Result(m, first) : null, after = Result(m, last);
        double waited = last.AtMs - (polled ? first.AtMs : _lastEnd);
        if (Condition(first, last, before, after) is { } condition)
        {
            var s = new Statement { Call = $"Game.WaitUntilAsync({condition}{(TimeoutMs(waited) is { } ms ? $", timeoutMs: {Code.Number(ms)}" : "")})" };
            s.Checks.Add($"Assert.True({Statement.Result}.Met);");
            _script.Add(s);
        }
        else if (after is EventsReadResult { TotalMatched: > 0 } && (!polled || before is EventsReadResult { TotalMatched: 0 })
            && Parameters(m, last) is EventsReadParams { Type.Length: > 0, Since: not null } read && read.Validate() == null)
        {
            var wait = new EventsWaitParams { Type = read.Type, Entity = read.Entity, Since = read.Since };
            string code = _writer.New(TimeoutMs(waited) is { } ms ? wait with { TimeoutMs = ms } : wait);
            _script.Add(new Statement { Call = $"Game.WaitForEventAsync({code})" });
        }
        else if (polled && before is SimState { Paused: false } a && after is SimState { Paused: false } b && b.Tick - a.Tick is > 0 and <= SimStepParams.MaxFrames)
        {
            long ticks = b.Tick - a.Tick;
            _script.Pending.Add($"The recording waited {Code.Number(ticks)} ticks here.");
            foreach (string step in new[] { "PauseAsync()", $"StepAsync({Code.Number(ticks)})", "ResumeAsync()" })
                _script.Add(new Statement { Call = $"Game.{step}" });
        }
        else if (polled && first.Error?.Code == last.Error?.Code && first.Result?.GetRawText() == last.Result?.GetRawText())
        {
            _script.Pending.Add($"The recording asked this {same.Count} times and got the same answer.");
        }
        else if (polled)
        {
            _script.Pending.Add($"{Script.TodoMark}the recording asked this {same.Count} times. If that was to wait for something, use WaitUntilAsync or WaitForEventAsync.");
        }
        else if (_changed)
        {
            _script.Pending.Add($"{Script.TodoMark}{(gap / 1000).ToString("0.#", CultureInfo.InvariantCulture)} s passed here. If the game needs that time, wait for what should happen with WaitUntilAsync or WaitForEventAsync.");
        }
    }

    /// <summary>Null: the default is long enough.</summary>
    private static int? TimeoutMs(double waited) =>
        waited <= 5000 ? null : (int)Math.Min(EventsWaitParams.MaxTimeoutMs, Math.Ceiling(waited * 2 / 1000) * 1000);

    /// <summary>The WaitCondition that tells the two answers apart, as code. Without an answer before, the last known speed counts.</summary>
    private string? Condition(RecordedCall first, RecordedCall last, object? before, object? after)
    {
        // Every method that has one of them means the entity it asks about.
        if (last.Params is not { ValueKind: JsonValueKind.Object } json
            || !(json.TryGetProperty("selector", out JsonElement s) || json.TryGetProperty("grid", out s))
            || s.ValueKind != JsonValueKind.String || !EntitySelector.TryParse(s.GetString()!, out _))
            return null;
        string entity = s.GetString()!;
        bool polled = first != last;

        if (polled && last.Method is Methods.EntitiesGet or Methods.EntitiesQuery
            && Exists(first, before) is { } was && Exists(last, after) is { } now && was != now)
        {
            var query = last.Method == Methods.EntitiesQuery ? ParametersOf<EntitiesQueryParams>(last) : null;
            // With a filter, no match doesn't mean that the entity is not there.
            WaitCondition? wait = query switch
            {
                null or { TypeContains: null, Near: null, Radius: null } => new() { Kind = now ? WaitKinds.Exists : WaitKinds.Gone, Entity = entity },
                { TypeContains: null, Near: { } point, Radius: { } radius } when now => new() { Kind = WaitKinds.Near, Entity = entity, Point = point, Radius = radius },
                _ => null,
            };
            return wait == null || wait.Validate() != null ? null : _writer.New(wait);
        }

        if (Motion(after) is not var (id, speed))
            return null;
        double? known = polled ? Motion(before)?.Speed : _speeds.TryGetValue(id, out double k) ? k : null;
        if (known is not { } earlier)
            return null;
        if (speed <= SlowSpeed && earlier >= SlowSpeed * 2)
            return _writer.New(new WaitCondition { Kind = WaitKinds.Slow, Entity = entity, MaxSpeed = SlowSpeed });
        // Not quite as fast as it was: the last bit takes the longest.
        return speed >= earlier + 1 ? _writer.New(new WaitCondition { Kind = WaitKinds.Fast, Entity = entity, MinSpeed = Math.Round(speed * 0.8, 1) }) : null;
    }

    private static bool? Exists(RecordedCall call, object? result) =>
        call.Error?.Code == ErrorCodes.NotFound ? false
        : result is EntityInfo ? true
        : result is EntitiesQueryResult q ? q.TotalMatched > 0
        : null;

    /// <summary>The entity's id and how fast it moved, when the result tells.</summary>
    private static (string Id, double Speed)? Motion(object? result) => result switch
    {
        EntityInfo { Velocity: { } v } e => (e.Id, EnvironmentMath.Length(v)),
        GridVelocityResult g => (g.GridId, EnvironmentMath.Length(g.Linear)),
        ShipStateResult s => (s.GridId, s.Motion.Speed),
        ShipControlResult s => (s.GridId, s.After.Speed),
        ShipStopResult s => (s.GridId, s.Motion.Speed),
        _ => null,
    };
}
