using System.ComponentModel;
using ModelContextProtocol.Server;
using SE2.TestFramework.Export;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Mcp.Tools;

public enum RecordAction { State, Start, Stop }

/// <summary>Recording the calls to the game, and making a test of them.</summary>
internal sealed class RecordTools(GameSession game)
{
    /// <summary>More than this is not worth a model's context.</summary>
    private const int MaxCodeLength = 60_000;

    [McpServerTool(Name = "record", Destructive = false)]
    [Description("Records every call to the game, also ones from se2test and other clients, to make a test with record_export. One recording at a time: start refuses to drop one that was not exported.")]
    public async Task<string> Record(
        [Description("What to do (default state)")] RecordAction action = RecordAction.State,
        [Description("For start: a name for the recording and its test")] string? name = null,
        [Description("For start: lose the last recording if it was not exported")] bool discard = false,
        CancellationToken ct = default)
    {
        if ((name != null || discard) && action != RecordAction.Start)
            throw new ToolException("name and discard go with action start.");
        using var client = game.Connect();
        switch (action)
        {
            case RecordAction.Start:
                return Reply.Json(await client.StartRecordingAsync(name, discard: discard, ct: ct));
            case RecordAction.Stop:
                Recording r = await client.StopRecordingAsync(notKept: true, ct);
                return Reply.Json(new { r.Name, Calls = r.Calls.Count, r.Dropped, Cut = r.Calls.Count(c => c.ParamsCut || c.ResultCut), Next = "record_export" });
            default:
                return Reply.Json(await client.GetRecordingStateAsync(ct));
        }
    }

    [McpServerTool(Name = "record_export", Destructive = false)]
    [Description("The recording (running or last) as a C# xUnit test for SE2.TestFramework.Sdk. Returns the code, or writes it to path. Work through its TODO comments.")]
    public async Task<string> Export(
        [Description("Full path of a new .cs file (default: return the code)")] string? path = null,
        [Description("Name of the test class (default: from the recording's name)")] string? className = null,
        CancellationToken ct = default)
    {
        if (path != null && !(Path.IsPathFullyQualified(path) && path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)))
            throw new ToolException("path must be a full path that ends in .cs.");
        if (path != null && RecordingFile.CheckNew(path) is { } problem)
            throw new ToolException(problem);
        using var client = game.Connect();
        ExportResult r = TestExporter.ToXunit(await client.GetRecordingAsync(ct), className);
        if (path == null)
            return r.Code.Length <= MaxCodeLength ? r.Code : throw new ToolException($"The test is too long to return ({r.Code.Length} characters). Give a path to write it to.");
        try { RecordingFile.WriteNew(path, r.Code); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new ToolException(ex.Message); }
        return Reply.Json(new { Path = path, r.ClassName, r.Calls, r.Todos });
    }
}
