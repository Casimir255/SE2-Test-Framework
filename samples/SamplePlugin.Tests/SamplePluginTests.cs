using System.Reflection;
using SE2.TestFramework.Client;
using SE2.TestFramework.Protocol;
using SE2.TestFramework.Sdk;
using Xunit;
using Xunit.Abstractions;

namespace SamplePlugin.Tests;

public sealed class Game : Se2GameFixture
{
    private static string PluginPath => typeof(Game).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "PluginPath").Value!;

    protected override Se2GameOptions Options => new() { Plugins = { PluginPath } };
}

[CollectionDefinition("game")]
public sealed class GameCollection : ICollectionFixture<Game>;

[Collection("game")]
public sealed class SamplePluginTests(Game game, ITestOutputHelper output) : Se2Test(game, output)
{
    private sealed record State(double SpeedLimit, int Greetings);

    [Fact]
    public async Task Plugin_is_loaded()
    {
        var plugins = await Game.ListPluginsAsync();
        Assert.Contains(plugins, p => p.Name == "SamplePlugin" && p.Loaded && p.Problems.Count == 0);
    }

    [Fact]
    public async Task Speed_limit_can_be_changed()
    {
        await Game.CallPluginAsync("sample.setSpeedLimit", new { value = 42.5 });
        var state = await Game.CallPluginAsync<State>("sample.getState");
        Assert.Equal(42.5, state!.SpeedLimit);
    }

    [Fact]
    public async Task Negative_speed_limit_is_refused()
    {
        var ex = await Assert.ThrowsAsync<Se2RpcException>(() => Game.CallPluginAsync("sample.setSpeedLimit", new { value = -1 }));
        Assert.Equal(ErrorCodes.PluginMethodFailed, ex.Code);
        Assert.Contains("must be positive", ex.Message);
    }

    [Fact]
    public async Task Greeting_shows_up_in_the_game_log()
    {
        long mark = (await Game.MarkAsync()).Mark;
        await Game.CallPluginAsync("sample.greet", new { name = "tester" });
        var log = await Game.ReadLogAsync(new LogReadParams { Since = mark, Contains = "hello tester" });
        Assert.Single(log.Entries);
    }

    [Fact]
    public async Task World_is_usable()
    {
        Assert.NotNull((await Game.GetPlayerAsync()).Character);
        long before = (await Game.PauseAsync()).Tick;
        long after = (await Game.StepAsync(30)).Tick;
        await Game.ResumeAsync();
        Assert.Equal(30, after - before);
    }
}

/// <summary>Shows that a logged exception is noticed, by expecting exactly one.</summary>
[Collection("game")]
public sealed class ErrorDetectionTests(Game game, ITestOutputHelper output) : Se2Test(game, output)
{
    protected override bool IsExpected(ErrorEntry error) => error.Message.Contains("sample failure");

    [Fact]
    public async Task Logged_exception_is_reported()
    {
        long mark = (await Game.MarkAsync()).Mark;
        await Game.CallPluginAsync("sample.logException");
        var errors = (await Game.GetErrorsAsync(mark)).Errors;
        Assert.Contains(errors, e => e.Kind == ErrorKinds.Exception && e.Message.Contains("sample failure"));
    }
}
