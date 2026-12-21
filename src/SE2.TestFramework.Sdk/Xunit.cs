using SE2.TestFramework.Client;
using SE2.TestFramework.Protocol;
using Xunit;
using Xunit.Abstractions;

namespace SE2.TestFramework.Sdk;

/// <summary>
/// Starts the game once and shares it between test classes. Derive from it, return your plugin from
/// <see cref="Options"/>, and use it as an xUnit collection fixture so tests run one at a time:
/// <code>
/// public sealed class Game : Se2GameFixture
/// {
///     protected override Se2GameOptions Options => new() { Plugins = { @"..\MyPlugin.dll" } };
/// }
///
/// [CollectionDefinition("game")]
/// public sealed class GameCollection : ICollectionFixture&lt;Game&gt;;
/// </code>
/// </summary>
public abstract class Se2GameFixture : IAsyncLifetime
{
    private Se2Game? _game;

    protected abstract Se2GameOptions Options { get; }

    public Se2Client Client => (_game ?? throw new InvalidOperationException("The game is not running.")).Client;

    public virtual async Task InitializeAsync() => _game = await Se2Game.StartAsync(Options);

    public virtual async Task DisposeAsync()
    {
        if (_game != null)
            await _game.DisposeAsync();
    }
}

/// <summary>
/// Base class for a test class. It marks the log before each test, and afterwards fails the test if
/// the game or a plugin logged an exception, a failed assertion or an error. On failure the message
/// has the log lines from that test.
/// </summary>
public abstract class Se2Test(Se2GameFixture fixture, ITestOutputHelper? output = null) : IAsyncLifetime
{
    private long _mark;

    protected Se2Client Game => fixture.Client;

    /// <summary>False: errors are written to the output, but don't fail the test.</summary>
    protected virtual bool FailOnErrors => true;

    /// <summary>True: also fail on exceptions that passed through a tested plugin, even if it caught them.</summary>
    protected virtual bool FailOnThrown => false;

    /// <summary>Return true to accept an error this test causes on purpose.</summary>
    protected virtual bool IsExpected(ErrorEntry error) => false;

    public virtual async Task InitializeAsync() => _mark = (await Game.MarkAsync(GetType().Name)).Mark;

    public virtual async Task DisposeAsync()
    {
        var errors = await Game.GetErrorsAsync(_mark, includeThrown: true);
        var lines = (await Game.ReadLogAsync(new LogReadParams { Since = _mark, Limit = 200 })).Entries;
        if (output != null)
            foreach (var e in lines)
                output.WriteLine($"{e.Time:HH:mm:ss.fff} [{e.Source}] {e.Message}");

        if (FailOnErrors)
            ErrorCheck.Verify(errors, FailOnThrown, IsExpected, lines);
    }
}

public static class ErrorCheck
{
    /// <summary>Throws an assertion failure when there are errors that count.</summary>
    public static void Verify(ErrorsSinceResult result, bool failOnThrown, Func<ErrorEntry, bool> isExpected, IReadOnlyList<LogEntry> log)
    {
        var bad = result.Errors.Where(e => (failOnThrown || e.Kind != ErrorKinds.Thrown) && !isExpected(e)).ToList();
        string? text =
            bad.Count > 0 ? $"{bad.Count} error(s) during the test:\n{string.Join("\n", bad.Select(e => $"[{e.Source}] {e.Kind}: {e.Message}"))}"
            : result.Dropped ? "The agent dropped some errors from this test (too many)."
            : result.Warning; // it could not watch the log, so "no errors" would be a guess
        if (text != null)
            Assert.Fail($"{text}\n\nLog of this test:\n{string.Join("\n", log.TakeLast(50).Select(e => $"{e.Time:HH:mm:ss.fff} [{e.Source}] {e.Message}"))}");
    }
}
