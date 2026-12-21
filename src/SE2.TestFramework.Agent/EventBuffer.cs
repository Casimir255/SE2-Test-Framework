using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Agent;

/// <summary>What events.read and events.wait look for. Compares recorded text only, so entities that are gone match too.</summary>
public sealed class EventFilter
{
    private readonly string? _type;
    private readonly EntitySelector? _entity;
    private readonly string? _playerId;
    private readonly string? _playerName;

    /// <param name="type">A type or its first part; null for all.</param>
    /// <param name="entity">Entity selector; null for all.</param>
    /// <param name="playerId">Id of the local player's character, for player:local.</param>
    /// <param name="playerName">Name of the local player, which outlives the character.</param>
    public EventFilter(string? type = null, string? entity = null, string? playerId = null, string? playerName = null)
    {
        _type = type;
        _entity = entity == null ? null : EntitySelector.Parse(entity);
        _playerId = playerId;
        _playerName = playerName;
    }

    public bool Matches(GameEvent e) => EventTypes.Matches(_type, e.Type) && (_entity == null || MatchesEntity(e, _entity));

    private bool MatchesEntity(GameEvent e, EntitySelector wanted) => wanted.Kind switch
    {
        SelectorKind.Id => e.EntityId == wanted.Value || e.GridId == wanted.Value || e.SeatId == wanted.Value,
        SelectorKind.Name => Same(e.Name, wanted.Value) || Same(e.GridName, wanted.Value),
        _ => (_playerId != null && e.EntityId == _playerId) || (e.Kind == "Character" && _playerName != null && Same(e.Name, _playerName)),
    };

    private static bool Same(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The newest game events with their own sequence numbers, and the calls that wait for the next one.
/// Plain .NET, any thread. <see cref="Add"/> runs inside game code, so it only queues and compares.
/// </summary>
public sealed class EventBuffer(int capacity = 10_000)
{
    public const int MaxWaiters = 32;

    private readonly object _lock = new();
    private readonly Queue<GameEvent> _events = new();
    /// <summary>Apart, because one explosion makes thousands and must not push out what a test waits for.</summary>
    private readonly Queue<GameEvent> _damage = new();
    private readonly List<Waiter> _waiters = new();
    private long _seq;
    private long _lastDropped;

    private sealed class Waiter(EventFilter filter)
    {
        public EventFilter Filter { get; } = filter;
        public TaskCompletionSource<GameEvent> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>The sequence number of the newest event.</summary>
    public long Mark
    {
        get { lock (_lock) return _seq; }
    }

    /// <summary>Sets the event's number and time.</summary>
    public void Add(GameEvent e)
    {
        lock (_lock)
        {
            e = e with { Seq = ++_seq, Time = DateTimeOffset.Now };
            var queue = e.Type == EventTypes.BlockDamaged ? _damage : _events;
            queue.Enqueue(e);
            if (queue.Count > capacity)
                _lastDropped = Math.Max(_lastDropped, queue.Dequeue().Seq);
            for (int i = _waiters.Count - 1; i >= 0; i--)
            {
                if (!_waiters[i].Filter.Matches(e))
                    continue;
                _waiters[i].Done.TrySetResult(e);
                _waiters.RemoveAt(i);
            }
        }
    }

    private IEnumerable<GameEvent> InOrder() => _damage.Count == 0 ? _events : _events.Concat(_damage).OrderBy(e => e.Seq);

    public EventsReadResult Read(EventFilter filter, long? since, int limit, string? warning = null)
    {
        lock (_lock)
        {
            CheckMark(since);
            var hits = InOrder().Where(e => e.Seq > (since ?? 0) && filter.Matches(e)).ToList();
            return new EventsReadResult
            {
                Events = hits.TakeLast(Math.Max(1, limit)).ToList(),
                TotalMatched = hits.Count,
                Mark = _seq,
                Dropped = DroppedSince(since),
                Warning = warning,
            };
        }
    }

    /// <summary>
    /// The first match after a mark: at once when it is in the buffer already, else when it happens.
    /// Throws <see cref="ErrorCodes.EngineTimeout"/> when it doesn't in time.
    /// </summary>
    public async Task<GameEvent> WaitAsync(EventFilter filter, long since, TimeSpan timeout, string what, CancellationToken ct = default)
    {
        Waiter w;
        // One lock for looking and signing up, so no event can slip in between.
        lock (_lock)
        {
            CheckMark(since);
            if (InOrder().FirstOrDefault(e => e.Seq > since && filter.Matches(e)) is { } found)
                return found;
            if (_waiters.Count >= MaxWaiters)
                throw new RpcException(ErrorCodes.InvalidParams, $"Too many concurrent event waits (max {MaxWaiters}).");
            _waiters.Add(w = new Waiter(filter));
        }
        try
        {
            return await w.Done.Task.WaitAsync(timeout, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            bool dropped;
            lock (_lock)
                dropped = DroppedSince(since);
            throw new RpcException(ErrorCodes.EngineTimeout, FormattableString.Invariant($"No {what} within {timeout.TotalSeconds:0.###} s.")
                + (dropped ? " Some events after the mark were already dropped from the buffer, so it may have been one of those." : ""));
        }
        finally
        {
            lock (_lock)
                _waiters.Remove(w);
        }
    }

    /// <summary>Ends every wait with this error.</summary>
    public void FailWaiters(Exception error)
    {
        lock (_lock)
        {
            foreach (Waiter w in _waiters)
                w.Done.TrySetException(error);
            _waiters.Clear();
        }
    }

    private bool DroppedSince(long? since) => since is { } s && _lastDropped > s;

    /// <summary>Such a mark comes from another game run (or is a log mark) and would hide events silently.</summary>
    private void CheckMark(long? since)
    {
        if (since > _seq)
            throw new RpcException(ErrorCodes.InvalidParams,
                $"since {since} is newer than the newest event ({_seq}). Take the mark with {Methods.EventsMark}, in the same game run.");
    }
}
