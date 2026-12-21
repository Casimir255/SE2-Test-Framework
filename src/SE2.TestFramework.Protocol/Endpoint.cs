using System.Text.Json;

namespace SE2.TestFramework.Protocol;

/// <summary>Where a running agent listens. Written by the agent, read by clients.</summary>
public sealed record EndpointInfo
{
    public int Port { get; init; }
    public string Token { get; init; } = "";
    public int Pid { get; init; }
    public string GameVersion { get; init; } = "";
    public string AgentVersion { get; init; } = "";
    public DateTimeOffset StartedAt { get; init; }

    public Uri RpcUri => new($"http://127.0.0.1:{Port}{ProtocolInfo.RpcPath}");
}

public static class EndpointFile
{
    /// <summary>%LOCALAPPDATA%\se2-test-framework\agent.json</summary>
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "se2-test-framework", "agent.json");

    public static void Write(EndpointInfo info, string? path = null)
    {
        path ??= DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(info, Json.Indented));
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Null when there is no readable file. Another program (a virus scanner) can hold a new file for a moment: tries again.</summary>
    public static EndpointInfo? TryRead(string? path = null)
    {
        path ??= DefaultPath;
        for (int tries = 1; ; tries++)
        {
            try
            {
                return File.Exists(path) ? JsonSerializer.Deserialize<EndpointInfo>(File.ReadAllText(path), Json.Options) : null;
            }
            catch (JsonException) { return null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (tries == 10)
                    return null;
                Thread.Sleep(50);
            }
        }
    }

    /// <summary>Deletes the file only if it still describes this process (another agent may own it now).</summary>
    public static void DeleteIfOwned(int pid, string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            if (TryRead(path) is { } info && info.Pid == pid)
                File.Delete(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
