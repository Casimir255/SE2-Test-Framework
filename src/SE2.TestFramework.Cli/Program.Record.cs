using System.CommandLine;
using SE2.TestFramework.Export;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Cli;

/// <summary>The record commands: what the agent was asked, as a file and as a test.</summary>
internal static partial class Program
{
    private static async Task<int> RecordStart(ParseResult args)
    {
        using var client = Connect(args);
        PrintRecording(args, await client.StartRecordingAsync(SessionArgs.Label(args), args.GetValue(RecordArgs.All), args.GetValue(RecordArgs.Discard)));
        return 0;
    }

    private static async Task<int> RecordState(ParseResult args)
    {
        using var client = Connect(args);
        PrintRecording(args, await client.GetRecordingStateAsync());
        return 0;
    }

    private static async Task<int> RecordStop(ParseResult args)
    {
        string path = RecordArgs.NewFile(args, RecordArgs.Out);
        using var client = Connect(args);
        int code = SaveRecording(args, path, await client.StopRecordingAsync(notKept: true));
        // Only now it is safe: the next start may drop it.
        if (code == 0)
            await client.GetRecordingAsync();
        return code;
    }

    private static async Task<int> RecordSave(ParseResult args)
    {
        string path = RecordArgs.NewFile(args, RecordArgs.Out);
        using var client = Connect(args);
        return SaveRecording(args, path, await client.GetRecordingAsync());
    }

    private static int SaveRecording(ParseResult args, string path, Recording r)
    {
        try { RecordingFile.Save(path, r); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"{ex.Message} The game still has the recording: se2test record save --out <file>");
            return 1;
        }
        int cut = r.Calls.Count(c => c.ParamsCut || c.ResultCut);
        if (args.GetValue(CommandLine.Json)) { PrintJson(new { Path = path, r.Name, Calls = r.Calls.Count, r.Dropped, Cut = cut }); return 0; }
        Console.WriteLine($"{path}: \"{r.Name}\", {r.Calls.Count} calls{Lost(r.Dropped, cut)}");
        return 0;
    }

    private static Task<int> RecordExport(ParseResult args)
    {
        string recording = RecordArgs.Recording(args), path = RecordArgs.NewFile(args, RecordArgs.TestOut);
        try
        {
            ExportResult r = TestExporter.ToXunit(RecordingFile.Load(recording), args.GetValue(RecordArgs.Class));
            RecordingFile.WriteNew(path, r.Code);
            if (args.GetValue(CommandLine.Json)) PrintJson(new { Path = path, r.ClassName, r.Calls, r.Todos });
            else Console.WriteLine($"{path}: class {r.ClassName}, {r.Calls} calls, {r.Todos} TODO");
            return Task.FromResult(0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(ex.Message);
            return Task.FromResult(1);
        }
    }

    private static void PrintRecording(ParseResult args, RecordStateResult r)
    {
        if (args.GetValue(CommandLine.Json)) PrintJson(r);
        else if (r.Name == null) Console.WriteLine("nothing recorded");
        else Console.WriteLine($"{(r.Running ? "recording" : "stopped")}  \"{r.Name}\", since {r.StartedAt:HH:mm:ss}, {r.Calls} calls{Lost(r.Dropped, r.Cut)}");
    }

    private static string Lost(int dropped, int cut) =>
        (dropped > 0 ? $", FULL: {dropped} more were not kept" : "") + (cut > 0 ? $", {cut} with parameters or a result too large to keep" : "");
}
