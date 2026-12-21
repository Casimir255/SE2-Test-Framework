using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Agent;

/// <summary>
/// Log lines and errors with one shared sequence number, so a test can mark a point and ask what came
/// after. Plain .NET, any thread. Errors have their own ring: a chatty log can't push them out.
/// </summary>
public sealed class LogBuffer(int logCapacity = 5000, int errorCapacity = 1000)
{
    private const int MaxMessage = 8000;

    private readonly object _lock = new();
    private readonly Queue<LogEntry> _log = new();
    private readonly Queue<ErrorEntry> _errors = new();
    private long _seq;
    private long _lastDroppedLog;
    private long _lastDroppedError;

    /// <summary>The sequence number of the newest entry.</summary>
    public long Mark
    {
        get { lock (_lock) return _seq; }
    }

    public void Add(string source, string severity, string message, string? errorKind = null)
    {
        message = Trim(message);
        var now = DateTimeOffset.Now;
        lock (_lock)
        {
            long seq = ++_seq;
            _log.Enqueue(new LogEntry { Seq = seq, Time = now, Source = source, Severity = severity, Message = message });
            if (_log.Count > logCapacity)
                _lastDroppedLog = _log.Dequeue().Seq;
            if (errorKind == null)
                return;
            _errors.Enqueue(new ErrorEntry { Seq = seq, Time = now, Kind = errorKind, Source = source, Message = message });
            if (_errors.Count > errorCapacity)
                _lastDroppedError = _errors.Dequeue().Seq;
        }
    }

    public LogReadResult Read(LogReadParams p)
    {
        long since = p.Since ?? 0;
        lock (_lock)
        {
            var hits = _log.Where(e => e.Seq > since && SourceMatches(p.Source, e.Source)
                && (string.IsNullOrEmpty(p.Contains) || e.Message.Contains(p.Contains, StringComparison.OrdinalIgnoreCase)));
            return new LogReadResult
            {
                Entries = hits.TakeLast(Math.Max(1, p.Limit)).ToList(),
                Mark = _seq,
                Dropped = p.Since == null ? 0 : Math.Max(0, _lastDroppedLog - since),
            };
        }
    }

    public ErrorsSinceResult Errors(ErrorsSinceParams p, string? warning = null)
    {
        lock (_lock)
        {
            return new ErrorsSinceResult
            {
                Errors = _errors.Where(e => e.Seq > p.Since && (p.IncludeThrown || e.Kind != ErrorKinds.Thrown)).ToList(),
                Mark = _seq,
                Dropped = _lastDroppedError > p.Since,
                Warning = warning,
            };
        }
    }

    /// <summary>
    /// The game writes exceptions and failed assertions as plain lines without a severity
    /// (Log.WriteLine(Exception), DiagnosticHandlerBase.AssertionFailed), so tell them by their prefix.
    /// </summary>
    public static string? ClassifyPlainLine(string message)
    {
        string m = message.TrimStart();
        if (m.StartsWith("Exception occurred: ", StringComparison.Ordinal) && !m.StartsWith("Exception occurred: null", StringComparison.Ordinal))
            return ErrorKinds.Exception;
        if (m.StartsWith("Assertion Failure: ", StringComparison.Ordinal))
            return ErrorKinds.Assertion;
        return null;
    }

    private static bool SourceMatches(string? wanted, string actual) =>
        string.IsNullOrEmpty(wanted)
        || actual.Equals(wanted, StringComparison.OrdinalIgnoreCase)
        || (wanted.Equals("plugin", StringComparison.OrdinalIgnoreCase) && actual.StartsWith(LogSources.PluginPrefix, StringComparison.Ordinal));

    private static string Trim(string s) => s.Length <= MaxMessage ? s : s[..MaxMessage] + "... (cut)";
}
