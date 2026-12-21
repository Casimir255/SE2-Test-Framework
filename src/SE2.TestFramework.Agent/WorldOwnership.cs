using System.Runtime.CompilerServices;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Agent;

/// <summary>
/// Whose world is open (plain .NET, no game types; linked into the tests). A world is the object the game makes for each
/// load, so the same save opened again by the player is another world. It is the agent's only while the game still has the
/// one the agent's own load made, and says it was loaded from the container the agent asked for. Anything else, also
/// anything unknown, is the player's. Any thread.
/// </summary>
public sealed class WorldOwnership
{
    private readonly object _lock = new();
    private readonly ConditionalWeakTable<object, string> _ids = new();
    private object? _world;
    private string? _container;

    /// <summary>A name for this load of a world, different for every load.</summary>
    public string IdOf(object world) => _ids.GetValue(world, _ => Guid.NewGuid().ToString("N"));

    /// <summary>The agent's own load made this world.</summary>
    public void Claim(object world, string container)
    {
        lock (_lock)
            (_world, _container) = (world, container);
    }

    public void Release()
    {
        lock (_lock)
            (_world, _container) = (null, null);
    }

    /// <summary>The world of the agent's own load, which may not be finished yet.</summary>
    public bool IsOwnLoad(object? current)
    {
        lock (_lock)
            return current != null && ReferenceEquals(current, _world);
    }

    /// <param name="current">The world the game has now, or null.</param>
    /// <param name="container">What it was loaded from, or null when the game doesn't say.</param>
    public bool Owns(object? current, string? container)
    {
        lock (_lock)
        {
            if (current == null || !ReferenceEquals(current, _world) || string.IsNullOrEmpty(container))
                return false;
            if (container.Equals(_container, StringComparison.OrdinalIgnoreCase))
                return true;
            // The player saved it under a name of their own. It stays theirs.
            (_world, _container) = (null, null);
            return false;
        }
    }

    /// <summary>Why a call that was meant for one world of the agent's must not run now, or null.</summary>
    public RpcException? Refusal(string wanted, object? current, string? container) =>
        current == null ? new RpcException(ErrorCodes.WorldChanged, "The world this call was meant for is not open any more.")
        : IdOf(current) != wanted ? new RpcException(ErrorCodes.WorldChanged, "Another world is open than the one this call was meant for, so nothing was done.")
        : !Owns(current, container) ? new RpcException(ErrorCodes.WorldChanged, "The world this call was meant for is not the agent's any more (it is the player's own), so nothing was done.")
        : null;

    /// <summary>What happened between two looks at the game. A switch from one world to another is both.</summary>
    public static (bool Gone, bool Came) Change(bool had, object? before, bool has, object? now)
    {
        bool switched = had && has && !ReferenceEquals(before, now);
        return (had && (!has || switched), has && (!had || switched));
    }
}

/// <summary>The world the running call was meant for: the "world" of its request. Null: any.</summary>
public static class ExpectedWorld
{
    private static readonly AsyncLocal<string?> Current = new();

    /// <summary>Setting it lasts until the async method that did it returns.</summary>
    public static string? Id
    {
        get => Current.Value;
        set => Current.Value = value;
    }
}

/// <summary>One look at a load that is going on.</summary>
public sealed record WorldLoadLook
{
    /// <summary>The game still has the world of this load.</summary>
    public bool Own { get; init; }
    public bool AtMenu { get; init; }
    /// <summary>Its sessions are up, for this long.</summary>
    public TimeSpan? Up { get; init; }
    /// <summary>What it was loaded from. Null: the game doesn't say (yet).</summary>
    public string? Container { get; init; }
    /// <summary>What the game said about a failed load.</summary>
    public string? Error { get; init; }
}

/// <summary>Decides when the agent's load of a world is done, and why it failed.</summary>
public static class WorldLoading
{
    /// <summary>The game sets the container at the end of the load, which can be after the sessions show up.</summary>
    public static readonly TimeSpan ContainerPatience = TimeSpan.FromSeconds(30);

    private const string StaysOpen = "It counts as the player's own and stays open.";
    /// <summary>GameAppComponent.LoadGameAsync writes it, and then the exception.</summary>
    private const string Failed = "Loading of save '";
    private const string BadDefinition = "During definition validation of definition";

    /// <summary>True when the world is up and is the wanted one, false while it loads. Throws when that won't happen any more.</summary>
    public static bool IsDone(WorldLoadLook look, string name, string container)
    {
        if (!look.Own && !look.AtMenu)
            throw new RpcException(ErrorCodes.WorldChanged, $"Something else was opened in the game while '{name}' was loading. {StaysOpen}");
        if (look.Error != null)
            throw new RpcException(ErrorCodes.InternalError, $"Loading '{name}' failed: {look.Error.TrimEnd('.')}.{(look.AtMenu ? "" : " The game may still show its error dialog: it goes back to the menu once someone closes that.")}");
        if (look.AtMenu)
            throw new RpcException(ErrorCodes.InternalError, $"The game went back to the main menu: loading '{name}' failed (see the game log).");
        if (look.Up is not { } up)
            return false;
        if (string.IsNullOrEmpty(look.Container))
            return up < ContainerPatience ? false
                : throw new RpcException(ErrorCodes.WorldChanged, $"A world is up, but the game doesn't say whether it is '{name}'. {StaysOpen}");
        return look.Container.Equals(container, StringComparison.OrdinalIgnoreCase) ? true
            : throw new RpcException(ErrorCodes.WorldChanged, $"The game loaded {look.Container}, not '{name}' ({container}). {StaysOpen}");
    }

    /// <summary>The game's own error about a load in its log, or null.</summary>
    public static string? ErrorIn(IReadOnlyList<LogEntry> log)
    {
        for (int i = 0; i < log.Count; i++)
        {
            if (!log[i].Message.TrimStart().StartsWith(Failed, StringComparison.Ordinal))
                continue;
            string error = log.Skip(i + 1).FirstOrDefault(e => LogBuffer.ClassifyPlainLine(e.Message) == ErrorKinds.Exception) is { } thrown
                ? Short(thrown.Message) : log[i].Message.Trim();
            // The exception itself only says that some definition is bad.
            var bad = log.Where(e => e.Message.Contains(BadDefinition, StringComparison.Ordinal)).Select(e => Short(e.Message)).Distinct().ToList();
            return bad.Count == 0 ? error
                : $"{string.Join(" ", bad.Take(3))}{(bad.Count > 3 ? $" And {bad.Count - 3} more like this, see the game log." : "")} ({error})";
        }
        return null;
    }

    /// <summary>Without the stack trace.</summary>
    public static string Short(string error)
    {
        const string prefix = "Exception occurred: ";
        string text = string.Join(" ", error.Split('\n').Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith("at ", StringComparison.Ordinal) && !l.StartsWith("--- End of", StringComparison.Ordinal)).Take(6));
        if (text.StartsWith(prefix, StringComparison.Ordinal))
            text = text[prefix.Length..];
        return text.Length <= 800 ? text : text[..800] + "...";
    }

    /// <summary>
    /// Asks again and again until the answer is yes. The engine not answering in time means "not yet": it is busy while
    /// the game starts or loads. False when the time is up.
    /// </summary>
    public static async Task<bool> UntilAsync(Func<Task<bool>> look, TimeSpan limit, TimeSpan delay)
    {
        DateTime until = DateTime.UtcNow + limit;
        while (true)
        {
            try
            {
                if (await look().ConfigureAwait(false))
                    return true;
            }
            catch (RpcException ex) when (ex.Code == ErrorCodes.EngineTimeout) { }
            if (DateTime.UtcNow > until)
                return false;
            await Task.Delay(delay).ConfigureAwait(false);
        }
    }
}
