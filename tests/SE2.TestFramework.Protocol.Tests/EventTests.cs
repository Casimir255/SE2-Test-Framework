using System.CommandLine;
using System.Text.Json;
using SE2.TestFramework.Agent;
using SE2.TestFramework.Cli;
using SE2.TestFramework.Client;
using SE2.TestFramework.Protocol;
using Xunit;

namespace SE2.TestFramework.Protocol.Tests;

// ---------------------------------------------------------------- buffer

public class EventBufferTests
{
    private static readonly EventFilter All = new();
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(20);

    private static GameEvent Added(string id, string? name = null, string kind = "CubeGrid") =>
        new() { Type = EventTypes.EntityAdded, EntityId = id, Kind = kind, Name = name };

    private static GameEvent Destroyed(string id, string grid = "9:1", string gridName = "Blue Ship") =>
        new() { Type = EventTypes.BlockDestroyed, EntityId = id, Kind = "Armor", GridId = grid, GridName = gridName };

    [Fact]
    public void Events_are_numbered_and_read_after_a_mark()
    {
        var b = new EventBuffer();
        Assert.Equal(0, b.Mark);
        b.Add(Added("1:1"));
        long mark = b.Mark;
        b.Add(Added("2:1"));
        b.Add(Added("3:1"));

        var r = b.Read(All, mark, 100);
        Assert.Equal(["2:1", "3:1"], r.Events.Select(e => e.EntityId));
        Assert.Equal([2L, 3L], r.Events.Select(e => e.Seq));
        Assert.Equal(3, r.Mark);
        Assert.False(r.Dropped);
        Assert.NotEqual(default, r.Events[0].Time);
        Assert.Empty(b.Read(All, r.Mark, 100).Events);
        Assert.Equal(3, b.Read(All, null, 100).Events.Count);
    }

    [Fact]
    public void Limit_keeps_the_newest_and_counts_all()
    {
        var b = new EventBuffer();
        for (int i = 1; i <= 5; i++)
            b.Add(Added($"{i}:1"));
        var r = b.Read(All, 0, 2);
        Assert.Equal(["4:1", "5:1"], r.Events.Select(e => e.EntityId));
        Assert.Equal(5, r.TotalMatched);
    }

    [Fact]
    public void Damage_flood_does_not_push_out_other_events()
    {
        var b = new EventBuffer(capacity: 3);
        b.Add(Destroyed("1:1"));
        for (int i = 2; i <= 10; i++)
            b.Add(Destroyed($"{i}:1") with { Type = EventTypes.BlockDamaged });
        var r = b.Read(All, 0, 100);
        Assert.Equal([1L, 8L, 9L, 10L], r.Events.Select(e => e.Seq));
        Assert.True(r.Dropped);
    }

    [Fact]
    public void Full_buffer_drops_the_oldest_and_says_so()
    {
        var b = new EventBuffer(capacity: 3);
        for (int i = 1; i <= 5; i++)
            b.Add(Added($"{i}:1"));
        Assert.Equal([3L, 4L, 5L], b.Read(All, null, 100).Events.Select(e => e.Seq));
        Assert.True(b.Read(All, 1, 100).Dropped);
        Assert.False(b.Read(All, 2, 100).Dropped);
        Assert.False(b.Read(All, null, 100).Dropped);
    }

    [Fact]
    public void Filters_by_type_and_entity()
    {
        var b = new EventBuffer();
        b.Add(Added("9:1", "Blue Ship"));
        b.Add(Destroyed("10:1"));
        b.Add(Destroyed("11:1", "12:1", "Red Ship"));
        b.Add(new GameEvent { Type = EventTypes.PlayerSeated, EntityId = "20:1", Kind = "Character", Name = "Player One", SeatId = "10:1", GridId = "9:1", GridName = "Blue Ship" });

        long[] Seqs(EventFilter f) => b.Read(f, 0, 100).Events.Select(e => e.Seq).ToArray();
        Assert.Equal([2, 3], Seqs(new(EventTypes.BlockDestroyed)));
        Assert.Equal([2, 3], Seqs(new("BLOCK")));
        Assert.Equal([1, 2, 4], Seqs(new(entity: "id:9:1")));
        Assert.Equal([1, 2, 4], Seqs(new(entity: "name:blue ship")));
        Assert.Equal([2, 4], Seqs(new(entity: "10:1"))); // the seat too
        Assert.Equal([2], Seqs(new("block", "Blue Ship")));
        Assert.Equal([4], Seqs(new(entity: "player:local", playerId: "20:1")));
        Assert.Equal([4], Seqs(new(entity: "player:local", playerId: "99:1", playerName: "player one")));
        // A grid with the player's name is not the player.
        Assert.Empty(Seqs(new(entity: "player:local", playerName: "Blue Ship")));
    }

    [Fact]
    public async Task Wait_returns_the_first_match_already_there()
    {
        var b = new EventBuffer();
        b.Add(Destroyed("1:1"));
        long mark = b.Mark;
        b.Add(Added("2:1"));
        b.Add(Destroyed("3:1"));
        b.Add(Destroyed("4:1"));
        var wait = b.WaitAsync(new("block.destroyed"), mark, Long, "x");
        Assert.True(wait.IsCompleted);
        Assert.Equal("3:1", (await wait).EntityId);
    }

    [Fact]
    public async Task Wait_ends_with_the_next_match_only()
    {
        var b = new EventBuffer();
        b.Add(Destroyed("1:1"));
        var wait = b.WaitAsync(new("block", "id:9:1"), b.Mark, Long, "x");
        b.Add(Added("2:1"));
        b.Add(Destroyed("3:1", grid: "8:1", gridName: "Other"));
        Assert.False(wait.IsCompleted);
        b.Add(Destroyed("4:1"));
        b.Add(Destroyed("5:1"));
        var e = await wait;
        Assert.Equal("4:1", e.EntityId);
        Assert.Equal(4, e.Seq);
    }

    [Fact]
    public async Task Wait_times_out_with_a_clean_error()
    {
        var b = new EventBuffer();
        var ex = await Assert.ThrowsAsync<RpcException>(() => b.WaitAsync(All, 0, TimeSpan.FromMilliseconds(30), "block.destroyed event for 5:1"));
        Assert.Equal(ErrorCodes.EngineTimeout, ex.Code);
        Assert.Equal("No block.destroyed event for 5:1 within 0.03 s.", ex.Message);
    }

    [Fact]
    public async Task Timeout_says_when_the_match_may_have_been_dropped()
    {
        var b = new EventBuffer(capacity: 1);
        b.Add(Added("1:1"));
        b.Add(Added("2:1"));
        var ex = await Assert.ThrowsAsync<RpcException>(() => b.WaitAsync(new("block"), 0, TimeSpan.FromMilliseconds(20), "x"));
        Assert.Contains("dropped", ex.Message);
    }

    [Fact]
    public async Task Ended_waits_free_their_place()
    {
        var b = new EventBuffer();
        using var cts = new CancellationTokenSource();
        var waits = Enumerable.Range(0, EventBuffer.MaxWaiters).Select(_ => b.WaitAsync(All, 0, Long, "x", cts.Token)).ToList();
        await Assert.ThrowsAsync<RpcException>(() => b.WaitAsync(All, 0, Long, "x"));

        cts.Cancel();
        foreach (var w in waits)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => w);

        var next = b.WaitAsync(All, 0, Long, "x");
        b.FailWaiters(new RpcException(ErrorCodes.NoWorldLoaded, "gone"));
        Assert.Equal(ErrorCodes.NoWorldLoaded, (await Assert.ThrowsAsync<RpcException>(() => next)).Code);
    }

    [Fact]
    public async Task Marks_from_another_run_are_refused()
    {
        var b = new EventBuffer();
        Assert.Equal(ErrorCodes.InvalidParams, Assert.Throws<RpcException>(() => b.Read(All, 5, 10)).Code);
        Assert.Equal(ErrorCodes.InvalidParams, (await Assert.ThrowsAsync<RpcException>(() => b.WaitAsync(All, 5, Long, "x"))).Code);
    }

    [Fact]
    public async Task Many_threads_lose_nothing()
    {
        var b = new EventBuffer();
        var last = b.WaitAsync(new(entity: "id:7:1000"), 0, Long, "x");
        await Task.WhenAll(Enumerable.Range(1, 8).Select(t => Task.Run(() =>
        {
            for (int i = 1; i <= 1000; i++)
                b.Add(Added($"{t}:{i}"));
        })));
        Assert.Equal("7:1000", (await last).EntityId);
        Assert.Equal(Enumerable.Range(1, 8000).Select(i => (long)i), b.Read(All, 0, 10_000).Events.Select(e => e.Seq));
    }
}

// ---------------------------------------------------------------- wire types

public class EventMessageTests
{
    [Fact]
    public void Events_leave_out_what_does_not_apply()
    {
        var json = JsonSerializer.SerializeToElement(new GameEvent { Seq = 1, Type = EventTypes.EntityAdded, EntityId = "1:1", Kind = "CubeGrid" }, Json.Options);
        Assert.False(json.TryGetProperty("amount", out _));
        Assert.False(json.TryGetProperty("cell", out _));

        var damage = new GameEvent { Type = EventTypes.BlockDamaged, EntityId = "1:1", Cell = [1, -2, 3], Amount = 12.5, Health = 0 };
        var back = JsonSerializer.Deserialize<GameEvent>(JsonSerializer.Serialize(damage, Json.Options), Json.Options)!;
        Assert.Equal(damage.Cell, back.Cell);
        Assert.Equal(damage, back with { Cell = damage.Cell });
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("block", true)]
    [InlineData("Player.Seated", true)]
    [InlineData("block.", false)]
    [InlineData("blo", false)]
    [InlineData("block.exploded", false)]
    public void Types_are_checked(string? type, bool ok) => Assert.Equal(ok, new EventsReadParams { Type = type }.Validate() == null);

    [Fact]
    public void Requests_are_checked()
    {
        Assert.NotNull(new EventsReadParams { Limit = 0 }.Validate());
        Assert.NotNull(new EventsReadParams { Since = -1 }.Validate());
        Assert.NotNull(new EventsReadParams { Entity = "id:x" }.Validate());
        Assert.NotNull(new EventsWaitParams().Validate());
        Assert.NotNull(new EventsWaitParams { Type = "block", TimeoutMs = 0 }.Validate());
        Assert.NotNull(new EventsWaitParams { Type = "block", TimeoutMs = EventsWaitParams.MaxTimeoutMs + 1 }.Validate());
        Assert.Null(new EventsWaitParams { Type = "block", Entity = "Blue Ship", Since = 0 }.Validate());
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(@"C:\shots\a.png", true)]
    [InlineData(@"C:\shots\a.JPG", true)]
    [InlineData(@"\\server\share\a.png", true)]
    [InlineData(@"C:\shots\a.bmp", false)]
    [InlineData(@"C:\shots\a", false)]
    [InlineData(@"shots\a.png", false)]
    [InlineData(@"C:a.png", false)]
    [InlineData(@"\a.png", false)]
    [InlineData("", false)]
    [InlineData(@"C:\shots\a.txt:b.png", false)]
    [InlineData(@"\\?\C:\a.png", false)]
    [InlineData(@"\\.\pipe\a.png", false)]
    [InlineData(@"C:\shots\a?.png", false)]
    public void Screenshot_paths_are_checked(string? path, bool ok) => Assert.Equal(ok, new ScreenshotParams { Path = path }.Validate() == null);

    [Fact]
    public void Default_screenshot_paths_are_valid_and_new()
    {
        var now = DateTime.Now;
        string path = ScreenshotParams.NewDefaultPath(now);
        Assert.Null(new ScreenshotParams { Path = path }.Validate());
        Assert.EndsWith(@"se2-test-framework\screenshots", Path.GetDirectoryName(path));
        Assert.NotEqual(path, ScreenshotParams.NewDefaultPath(now.AddMilliseconds(1)));
    }

    [Fact]
    public async Task Client_refuses_bad_requests_before_sending()
    {
        using var client = new Se2Client(new EndpointInfo());
        await Assert.ThrowsAsync<ArgumentException>(() => client.ReadEventsAsync(new() { Type = "x" }));
        await Assert.ThrowsAsync<ArgumentException>(() => client.WaitForEventAsync(new()));
        await Assert.ThrowsAsync<ArgumentException>(() => client.TakeScreenshotAsync("a.png"));
    }
}

// ---------------------------------------------------------------- command line

public class EventArgsTests
{
    private static ParseResult Line(params string[] argv) => CommandLine.Parse(argv);

    [Fact]
    public void Events_read_filters()
    {
        Assert.Equal(new EventsReadParams(), EventArgsParser.Read(Line("events")));
        Assert.Equal(new EventsReadParams { Type = "block", Entity = "name:Blue Ship", Since = 12, Limit = 5 },
            EventArgsParser.Read(Line("events", "--type", "block", "--entity", "Blue Ship", "--since", "12", "--limit", "5")));
        Assert.Equal("mark", Line("events", "mark").CommandResult.Command.Name);
    }

    [Theory]
    [InlineData("events", "--type", "nope")]
    [InlineData("events", "--since", "-1")]
    [InlineData("events", "--since", "1.5")]
    [InlineData("events", "--limit", "0")]
    [InlineData("events", "--entity", "id:x")]
    public void Bad_filters_are_usage_errors(params string[] argv) =>
        Assert.Throws<FormatException>(() => EventArgsParser.Read(Line(argv)));

    [Fact]
    public void Wait_takes_a_type_and_a_time()
    {
        Assert.Equal(new EventsWaitParams { Type = "player.seated" }, EventArgsParser.Wait(Line("events", "wait", "--type", "player.seated")));
        Assert.Equal(new EventsWaitParams { Type = "block.destroyed", Entity = "id:5:1", Since = 3, TimeoutMs = 2500 },
            EventArgsParser.Wait(Line("events", "wait", "--type", "block.destroyed", "--entity", "5:1", "--since", "3", "--for", "2.5")));
    }

    [Theory]
    [InlineData("events", "wait")]
    [InlineData("events", "wait", "--type", "block", "--for", "0")]
    [InlineData("events", "wait", "--type", "block", "--for", "601")]
    [InlineData("events", "wait", "--type", "block", "--for", "NaN")]
    public void Bad_waits_are_usage_errors(params string[] argv) =>
        Assert.Throws<FormatException>(() => EventArgsParser.Wait(Line(argv)));

    [Fact]
    public void Screenshot_takes_a_path()
    {
        Assert.Equal(new ScreenshotParams(), EventArgsParser.Screenshot(Line("screenshot")));
        Assert.Equal(new ScreenshotParams { Path = @"C:\my shots\a.png", HideUi = true }, EventArgsParser.Screenshot(Line("screenshot", @"C:\my", @"shots\a.png", "--no-ui")));
        Assert.Equal(Path.GetFullPath("a.jpg"), EventArgsParser.Screenshot(Line("screenshot", "a.jpg")).Path);
        Assert.Throws<FormatException>(() => EventArgsParser.Screenshot(Line("screenshot", "a.gif")));
    }
}
