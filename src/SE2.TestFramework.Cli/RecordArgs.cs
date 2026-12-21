using System.CommandLine;
using SE2.TestFramework.Export;
using static SE2.TestFramework.Cli.CommandLine;

namespace SE2.TestFramework.Cli;

/// <summary>Reads the arguments of the record commands. Problems are FormatExceptions (usage errors).</summary>
internal static class RecordArgs
{
    public static readonly Option<bool> All = Flag("--all", "Also record ping and world state, which tools ask all the time");
    public static readonly Option<bool> Discard = Flag("--discard", "Lose the last recording if it was not saved");
    public static readonly Option<string> Out = Text("--out", "file.json", "The new file. Never overwrites one");
    public static readonly Option<string> TestOut = Text("--out", "Test.cs", "The new C# file. Never overwrites one");
    public static readonly Option<string> Format = Text("--format", "xunit", "Kind of test (default and only one: xunit)");
    public static readonly Option<string> Class = Text("--class", "name", "Name of the test class (default: from the recording's name)");

    /// <summary>Full path of a file that can be made. Checked before the recording is stopped.</summary>
    public static string NewFile(ParseResult args, Option<string> option)
    {
        if (args.GetValue(option) is not { Length: > 0 } text)
            throw new FormatException($"{args.CommandResult.Command.Name} needs --out <{option.HelpName}>.");
        string path = Path.GetFullPath(text);
        return RecordingFile.CheckNew(path) is { } problem ? throw new FormatException($"--out: {problem}") : path;
    }

    /// <summary>Full path of the recording to export.</summary>
    public static string Recording(ParseResult args)
    {
        if (args.GetValue(Format) is { } format && !format.Equals("xunit", StringComparison.OrdinalIgnoreCase))
            throw new FormatException($"--format: '{format}' is not known. Use xunit.");
        string text = SessionArgs.Label(args) ?? throw new FormatException("record export needs a recording, e.g. se2test record export fly.json --out FlyTests.cs.");
        string path = Path.GetFullPath(text);
        return File.Exists(path) ? path : throw new FormatException($"{path} does not exist.");
    }
}
