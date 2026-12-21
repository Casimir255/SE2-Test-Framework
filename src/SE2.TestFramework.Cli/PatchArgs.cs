using System.CommandLine;
using SE2.TestFramework.Protocol;
using static SE2.TestFramework.Cli.CommandLine;

namespace SE2.TestFramework.Cli;

/// <summary>Reads the arguments of the patches command. Problems are FormatExceptions (usage errors).</summary>
internal static class PatchArgs
{
    public static readonly Option<string> Plugin = Text("--plugin", "name", "Only methods patched by this plugin (part of its name)");
    public static readonly Option<bool> Conflicts = Flag("--conflicts", "Only methods that two or more plugins patch; exit code 1 if any");
    public static readonly Option<string[]> Dll = Texts("--dll", "file", "Read this plugin file instead of the running game (repeatable)");

    public static PatchesParams Filter(ParseResult args) => new() { Plugin = args.GetValue(Plugin), ConflictsOnly = args.GetValue(Conflicts) };

    /// <summary>Full paths. Empty: ask the running game.</summary>
    public static List<string> Files(ParseResult args)
    {
        var files = (args.GetValue(Dll) ?? []).Select(f => f.Length > 0 ? Path.GetFullPath(f) : throw new FormatException("--dll needs a file."))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return files.Find(f => !File.Exists(f)) is { } missing ? throw new FormatException($"--dll: {missing} does not exist.") : files;
    }
}
