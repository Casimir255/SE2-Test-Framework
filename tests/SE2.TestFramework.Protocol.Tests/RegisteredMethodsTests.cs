using System.Reflection;
using System.Text.RegularExpressions;
using SE2.TestFramework.Protocol;
using Xunit;

namespace SE2.TestFramework.Protocol.Tests;

/// <summary>
/// The other tests talk to a stand-in agent. The real one needs the game, so this reads its source: every method is
/// registered, by code that runs.
/// </summary>
public sealed class RegisteredMethodsTests
{
    [Fact]
    public void The_agent_registers_every_method()
    {
        string source = AgentSource();
        var groups = Regex.Matches(source, @"static void (Register\w+)\(RpcServer rpc\)\s*\{(.*?)\n    \}", RegexOptions.Singleline)
            .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
        Assert.NotEmpty(groups);
        // A group is called by Register or by another group that is.
        string running = Regex.Match(source, @"static void Register\(RpcServer rpc\)\s*\{(.*?)\n    \}", RegexOptions.Singleline).Groups[1].Value;
        var left = new Dictionary<string, string>(groups);
        while (left.Keys.FirstOrDefault(g => running.Contains($"{g}(rpc);")) is { } called)
        {
            running += left[called];
            left.Remove(called);
        }
        Assert.Empty(left.Keys);

        var missing = typeof(Methods).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral)
            .Select(f => f.Name).Where(name => !Regex.IsMatch(running, $@"Methods\.{name}\b"));
        Assert.Empty(missing);
    }

    private static string AgentSource()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "SE2.TestFramework.sln")))
            dir = dir.Parent;
        string game = Path.Combine(dir.FullName, "src", "SE2.TestFramework.Agent", "Game");
        return string.Join('\n', Directory.GetFiles(game, "AgentMethods*.cs").Select(File.ReadAllText)).Replace("\r", "");
    }
}
