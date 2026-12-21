using System.CommandLine;
using SE2.TestFramework.Inspect;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Cli;

/// <summary>The patches command: from the running game, or from plugin files.</summary>
internal static partial class Program
{
    private static async Task<int> PatchesCmd(ParseResult args)
    {
        PatchesParams filter = PatchArgs.Filter(args);
        List<string> files = PatchArgs.Files(args);
        var unreadable = new List<string>();
        PatchesResult r;
        if (files.Count > 0)
        {
            r = PatchInspector.Read(files, filter, unreadable);
        }
        else
        {
            using var client = Connect(args);
            r = await client.ListPatchesAsync(filter);
        }

        if (args.GetValue(CommandLine.Json)) PrintJson(r);
        else PrintPatches(r);
        foreach (string file in unreadable)
            Console.Error.WriteLine($"{file} could not be read, so its patches are missing here.");
        return unreadable.Count > 0 || (filter.ConflictsOnly && r.Conflicts > 0) ? 1 : 0;
    }

    private static void PrintPatches(PatchesResult r)
    {
        Console.WriteLine($"{r.Methods.Count} patched methods, {r.Conflicts} conflicts, {r.Unknown.Count} unknown");
        foreach (var m in r.Methods)
        {
            Console.WriteLine(m.Target);
            if (m.Conflict is { } c)
                Console.WriteLine($"  CONFLICT ({c.Severity}) {string.Join(", ", c.Plugins)}: {c.Reason}");
            foreach (var p in m.Patches)
                Console.WriteLine($"  {p.Kind,-10} {(p.Plugin.Length > 0 ? p.Plugin : "?")}{(p.Agent ? " (agent)" : "")}  {p.Method}"
                    + $"{(p.CanSkip ? "  returns bool" : "")}{(p.Priority != PatchEntry.NormalPriority ? $"  priority {p.Priority}" : "")}"
                    + $"{(p.Owner != null ? $"  owner {p.Owner}" : "")}{(p.Note != null ? $"  ({p.Note})" : "")}");
        }
        foreach (var u in r.Unknown)
            Console.WriteLine($"unknown: {(u.Plugin is { Length: > 0 } plugin ? $"{plugin}, " : "")}{u.Where}: {u.Reason}");
        if (r.Note != null)
            Console.WriteLine($"note: {r.Note}");
    }
}
