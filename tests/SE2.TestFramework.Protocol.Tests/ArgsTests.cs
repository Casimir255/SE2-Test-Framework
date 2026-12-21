using System.CommandLine;
using System.CommandLine.Help;
using SE2.TestFramework.Agent;
using SE2.TestFramework.Cli;
using Xunit;

namespace SE2.TestFramework.Protocol.Tests;

/// <summary>What holds for every se2test command line. The commands' own options are tested next to their wire types.</summary>
public class ArgsTests
{
    [Theory]
    [InlineData("spawn --at -136,83,220 --name Ship")]
    [InlineData("spawn --at -136 83 220 --name Ship")] // what PowerShell sends for an unquoted -136,83,220
    [InlineData("--name Ship --at -136 83 220 spawn")]
    [InlineData("spawn --at=-136,83,220 --NAME=Ship")]
    public void Vector_options_accept_one_or_three_arguments(string line)
    {
        var args = CommandLine.Parse(line.Split(' '));
        Assert.Equal(new Vec3(-136, 83, 220), args.GetValue(EntityArgs.At));
        Assert.Equal("Ship", args.GetValue(EntityArgs.GridName));
        Assert.Equal("spawn", args.CommandResult.Command.Name);
        Assert.Empty(args.Words());
    }

    public static TheoryData<string, string> VectorOptions => new()
    {
        { "entities", "--near" }, { "teleport", "--offset" }, { "wait", "--point" }, { "spawn", "--at" },
        { "block", "--cell" }, { "block set", "--cell" }, { "inventory", "--cell" }, { "inventory move", "--to-cell" },
    };

    [Theory]
    [MemberData(nameof(VectorOptions))]
    public void Every_vector_option_takes_both_forms(string command, string option)
    {
        foreach (string value in new[] { "-5,0,-15", "-5 0 -15" })
        {
            var args = CommandLine.Parse($"{command} {option} {value} --json".Split(' '));
            var o = args.CommandResult.Command.Options.Single(x => x.Name == option);
            Assert.Equal("-5,0,-15", Assert.Single(args.GetResult(o)!.Tokens).Value);
            Assert.Empty(args.Words());
            Assert.True(args.GetValue(CommandLine.Json));
        }
    }

    [Fact]
    public void Plain_numbers_stay_positional()
    {
        var args = CommandLine.Parse("teleport 1 -2 3 --timeout 5".Split(' '));
        Assert.Equal("1 -2 3", string.Join(' ', args.Words()));
        Assert.Equal(5, args.GetValue(CommandLine.Timeout));
    }

    [Theory]
    [InlineData("--json ping")]
    [InlineData("PING --json")]
    [InlineData("ping -json --json")]
    [InlineData("--timeout 5 power --json 5:1 off")]
    [InlineData("inventory --json move 5:1")]
    public void Options_work_anywhere(string line) => Assert.True(CommandLine.Parse(line.Split(' ')).GetValue(CommandLine.Json));

    [Fact]
    public void Options_of_a_subcommand_may_come_before_it() =>
        Assert.True(BlockArgs.Set(CommandLine.Parse("--on", "block", "--rename", "set", "set", "5:1")) is { Enabled: true, CustomName: "set", Block: "id:5:1" });

    [Fact]
    public void The_last_value_wins()
    {
        var args = CommandLine.Parse("ping", "--timeout", "5", "--endpoint", "a.json", "--timeout", "6");
        Assert.Equal(6, args.GetValue(CommandLine.Timeout));
        Assert.Equal("a.json", args.GetValue(CommandLine.Endpoint));
    }

    [Theory]
    [InlineData("--json")]
    [InlineData("-x")]
    [InlineData("")]
    [InlineData("a=b:c")]
    [InlineData("\"quoted\" text")]
    [InlineData("@file")]
    public void Values_are_taken_as_they_are(string value) =>
        Assert.Equal(value, CommandLine.Parse("log", "--contains", value).GetValue(SessionArgs.Contains));

    [Fact]
    public void At_sign_is_not_a_response_file()
    {
        string file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "expanded");
            Assert.Equal(["@" + file], CommandLine.Parse("mark", "@" + file).Words());
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Words_after_a_double_dash_are_not_options() =>
        Assert.Equal(["--json", "x"], CommandLine.Parse("mark", "--", "--json", "x").Words());

    [Fact]
    public void Later_words_are_not_subcommands()
    {
        var args = CommandLine.Parse("block", "Blue", "set", "--name", "Lamp");
        Assert.Equal("name:Blue set", BlockArgs.Get(args).Grid);
    }

    [Theory]
    [InlineData("fly", "Unknown command 'fly'")]
    [InlineData("ping --fast", "Unknown option '--fast' for 'ping'")]
    [InlineData("get 5:1 --fast", "Unknown option '--fast' for 'get'")]
    [InlineData("ping --at 1,2,3", "Unknown option '--at' for 'ping'")]
    [InlineData("block set 5:1 --index 1", "Unknown option '--index' for 'block set'")]
    [InlineData("ping now", "'now'")]
    [InlineData("errors --since", "--since")]
    [InlineData("ping --timeout soon", "--timeout: 'soon' is not a number")]
    [InlineData("spawn X --at 1,2", "--at: ")]
    [InlineData("block 5:1 --cell 1,2,3.5", "--cell: ")]
    public void Usage_errors_say_what_is_wrong(string line, string message) =>
        Assert.Contains(message, Assert.Throws<FormatException>(() => CommandLine.Parse(line.Split(' '))).Message);

    public static TheoryData<string> EveryCommand
    {
        get
        {
            var all = new TheoryData<string>();
            void Add(Command command, string path)
            {
                all.Add(path);
                foreach (Command sub in command.Subcommands)
                    Add(sub, $"{path} {sub.Name}".Trim());
            }
            Add(Program.Commands(), "");
            return all;
        }
    }

    [Theory]
    [MemberData(nameof(EveryCommand))]
    public void Every_command_has_help(string path)
    {
        foreach (string help in new[] { "--help", "-h" })
        {
            var args = CommandLine.Parse([.. path.Split(' ', StringSplitOptions.RemoveEmptyEntries), help]);
            Assert.IsType<HelpAction>(args.Action);
            var output = new StringWriter();
            Assert.Equal(0, args.Invoke(new InvocationConfiguration { Output = output }));

            Command command = args.CommandResult.Command;
            string text = output.ToString();
            Assert.Contains($"se2test {path}".Trim(), text);
            Assert.All(command.Options.Cast<Symbol>().Concat(command.Subcommands).Concat(command.Arguments), s =>
            {
                Assert.False(string.IsNullOrEmpty(s.Description), $"{s.Name} has no description");
                Assert.Contains(s.Name, text);
            });
            Assert.Contains("--json", text);
        }
    }
}

/// <summary>Exit codes of the whole program.</summary>
public sealed class CliExitCodeTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"se2t-{Guid.NewGuid():N}.json");
    private readonly RpcServer _server = new();
    private readonly List<ErrorEntry> _errors = new();

    public CliExitCodeTests()
    {
        _server.Register(Methods.ErrorsSince, (_, _) => Task.FromResult<object?>(new ErrorsSinceResult { Errors = _errors }));
        _server.Start(ClientTests.FreePort(), attempts: 100);
        EndpointFile.Write(new EndpointInfo { Port = _server.Port, Token = _server.Token, Pid = Environment.ProcessId }, _file);
    }

    public void Dispose()
    {
        _server.Dispose();
        File.Delete(_file);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(2, "--json")]
    [InlineData(2, "fly")]
    [InlineData(2, "ping", "--fast")]
    [InlineData(2, "get")]
    [InlineData(0, "--help")]
    [InlineData(0, "block", "set", "-h")]
    [InlineData(1, "ping", "--endpoint", "no-such-file.json")]
    public async Task Usage_errors_are_2_and_agent_errors_1(int code, params string[] argv) => Assert.Equal(code, await Program.Main(argv));

    [Theory]
    [InlineData]
    [InlineData("--json")]
    public async Task Errors_exits_1_when_there_are_any(params string[] more)
    {
        string[] argv = ["errors", "--endpoint", _file, .. more];
        Assert.Equal(0, await Program.Main(argv));
        _errors.Add(new ErrorEntry { Message = "boom" });
        Assert.Equal(1, await Program.Main(argv));
    }
}
