namespace SE2.TestFramework.Extensibility;

/// <summary>Which game thread a <see cref="TestRpcAttribute"/> method runs on.</summary>
public enum TestThread
{
    /// <summary>Right after the server scene's tick: entities, grids, physics. Needs a loaded world.</summary>
    ServerTick = 0,
    /// <summary>Right after the client scene's tick: local player, UI state. Needs a loaded world.</summary>
    ClientTick = 1,
    /// <summary>The engine thread's update queue. Works in the main menu too; don't touch entities here.</summary>
    Engine = 2,
    /// <summary>A thread-pool thread. Only for the plugin's own thread-safe state.</summary>
    Any = 3,
}

/// <summary>
/// Makes a static method of a plugin callable from tests, as a JSON-RPC method on the test agent:
/// <code>
/// [TestRpc("myplugin.getState")]
/// private static object GetState() => new { Enabled, Speed };
///
/// [TestRpc("myplugin.setSpeed")]
/// private static void SetSpeed(double speed) => Speed = speed;
/// </code>
/// Any visibility works. Parameters are matched by name; ones with a default value are optional.
/// Return plain data (numbers, strings, records, lists), not game objects.
/// </summary>
/// <param name="name">Must contain a dot, e.g. "myplugin.getState".</param>
[AttributeUsage(AttributeTargets.Method)]
public sealed class TestRpcAttribute(string name) : Attribute
{
    public string Name { get; } = name;
    public TestThread Thread { get; init; } = TestThread.ServerTick;
}
