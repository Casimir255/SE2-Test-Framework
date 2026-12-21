using System.Text;
using System.Text.Json;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Export;

/// <summary>Recordings and tests on disk. Nothing is ever overwritten.</summary>
public static class RecordingFile
{
    /// <summary>Null when a new file can be made there, else the problem.</summary>
    public static string? CheckNew(string path) =>
        File.Exists(path) || Directory.Exists(path) ? $"{path} already exists, and is not overwritten."
        : Directory.Exists(Path.GetDirectoryName(Path.GetFullPath(path))) ? null
        : $"The folder of {path} does not exist.";

    /// <summary>An IOException when the file exists.</summary>
    public static void WriteNew(string path, string text)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var writer = new StreamWriter(file, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(text.ReplaceLineEndings());
    }

    public static void Save(string path, Recording recording) => WriteNew(path, JsonSerializer.Serialize(recording, Json.Indented));

    /// <summary>A FormatException when it is not a recording.</summary>
    public static Recording Load(string path)
    {
        Recording? r;
        try { r = JsonSerializer.Deserialize<Recording>(File.ReadAllText(path), TestExporter.Reading); }
        catch (JsonException ex) { throw new FormatException($"{path} is not a recording: {ex.Message}"); }
        // Without a start time it is some other JSON object.
        return r is { StartedAt.Year: > 1 } ? r : throw new FormatException($"{path} is not a recording made with se2test record.");
    }
}
