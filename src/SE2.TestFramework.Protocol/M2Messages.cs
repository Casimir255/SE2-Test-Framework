namespace SE2.TestFramework.Protocol;

// ---- plugins.list ----

public sealed record PluginInfo
{
    /// <summary>The entry as given to the game's -plugins: argument.</summary>
    public string Path { get; init; } = "";
    public string Name { get; init; } = "";
    public string? Version { get; init; }
    /// <summary>The game loaded the assembly and created its IPlugin.</summary>
    public bool Loaded { get; init; }
    /// <summary>Why it is not loaded.</summary>
    public string? Error { get; init; }
    /// <summary>[TestRpc] methods this plugin adds.</summary>
    public List<string> Methods { get; init; } = new();
    /// <summary>[TestRpc] methods that were found but can't be used, and why.</summary>
    public List<string> Problems { get; init; } = new();
}

// ---- log.* / errors.since ----

public static class LogSources
{
    public const string Game = "game";
    public const string Agent = "agent";
    /// <summary>Plugin sources are "plugin:&lt;assembly name&gt;".</summary>
    public const string PluginPrefix = "plugin:";
}

public static class ErrorKinds
{
    /// <summary>The game logged an exception.</summary>
    public const string Exception = "exception";
    /// <summary>A failed game assertion (release builds log them and carry on).</summary>
    public const string Assertion = "assertion";
    /// <summary>A game log line with severity Error or Critical.</summary>
    public const string LogError = "error";
    /// <summary>An exception thrown while a plugin under test was on the stack. It may have been
    /// caught, so it does not count as a failure unless asked for.</summary>
    public const string Thrown = "thrown";
}

public sealed record LogEntry
{
    /// <summary>Position in the agent's log, increasing by one per entry. Marks are positions too.</summary>
    public long Seq { get; init; }
    public DateTimeOffset Time { get; init; }
    public string Source { get; init; } = "";
    public string Severity { get; init; } = "Info";
    public string Message { get; init; } = "";
}

public sealed record ErrorEntry
{
    public long Seq { get; init; }
    public DateTimeOffset Time { get; init; }
    /// <summary>See <see cref="ErrorKinds"/>.</summary>
    public string Kind { get; init; } = "";
    public string Source { get; init; } = "";
    public string Message { get; init; } = "";
}

public sealed record LogMarkParams
{
    /// <summary>Written to the agent log, so the mark can be found there later (e.g. the test name).</summary>
    public string? Label { get; init; }
}

public sealed record LogMark
{
    /// <summary>Pass this as "since" to get only what came after.</summary>
    public long Mark { get; init; }
    public DateTimeOffset Time { get; init; }
}

public sealed record LogReadParams
{
    /// <summary>Only entries after this mark.</summary>
    public long? Since { get; init; }
    /// <summary>Keep the newest N matches.</summary>
    public int Limit { get; init; } = 100;
    public string? Contains { get; init; }
    /// <summary>Exact source ("game", "agent", "plugin:MyPlugin"), or "plugin" for every plugin.</summary>
    public string? Source { get; init; }
}

public sealed record LogReadResult
{
    public List<LogEntry> Entries { get; init; } = new();
    /// <summary>Mark for the next read.</summary>
    public long Mark { get; init; }
    /// <summary>Entries after "since" that were already dropped from the agent's buffer.</summary>
    public long Dropped { get; init; }
}

public sealed record ErrorsSinceParams
{
    public long Since { get; init; }
    /// <summary>Also return <see cref="ErrorKinds.Thrown"/> entries.</summary>
    public bool IncludeThrown { get; init; }
}

public sealed record ErrorsSinceResult
{
    public List<ErrorEntry> Errors { get; init; } = new();
    public long Mark { get; init; }
    /// <summary>Some errors after "since" were already dropped from the agent's buffer.</summary>
    public bool Dropped { get; init; }
    /// <summary>Set when the agent can't watch the game log on this build, so "no errors" proves nothing.</summary>
    public string? Warning { get; init; }
}
