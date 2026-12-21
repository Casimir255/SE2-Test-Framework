using Keen.VRage.Core.Plugins;
using Keen.VRage.Library.Diagnostics;
using SE2.TestFramework.Extensibility;

namespace SamplePlugin;

/// <summary>The plugin: it holds a speed limit and greets people in the game log.</summary>
public sealed class SamplePlugin : IPlugin
{
    internal static double SpeedLimit { get; private set; } = 100;
    internal static int Greetings { get; private set; }

    internal static void SetSpeedLimit(double value)
    {
        if (value <= 0)
            throw new ArgumentOutOfRangeException(nameof(value), "The speed limit must be positive.");
        SpeedLimit = value;
    }

    internal static void Greet(string name)
    {
        Greetings++;
        Log.Default.WriteLine($"SamplePlugin: hello {name}");
    }
}

/// <summary>What the tests may see and do. None of it runs unless the test agent calls it.</summary>
internal static class TestHooks
{
    public sealed record State(double SpeedLimit, int Greetings);

    [TestRpc("sample.getState")]
    private static State GetState() => new(SamplePlugin.SpeedLimit, SamplePlugin.Greetings);

    [TestRpc("sample.setSpeedLimit")]
    private static void SetSpeedLimit(double value) => SamplePlugin.SetSpeedLimit(value);

    [TestRpc("sample.greet", Thread = TestThread.Engine)]
    private static void Greet(string name = "world") => SamplePlugin.Greet(name);

    /// <summary>Logs an exception the way the game does, to show that a test notices.</summary>
    [TestRpc("sample.logException", Thread = TestThread.Engine)]
    private static void LogException() => Log.Default.WriteLine(new InvalidOperationException("sample failure"));
}
