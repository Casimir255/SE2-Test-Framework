using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace SE2.TestFramework.Protocol;

/// <summary>
/// What se2test asks the loader plugin to do in the next start of the game, instead of arguments on the game's command
/// line. Also compiled into the loader, see <see cref="LaunchFiles"/>.
/// </summary>
public sealed record LaunchRequest
{
    public const int CurrentVersion = 2;
    public const int MaxBytes = 64 * 1024;
    /// <summary>Long enough for a slow Steam. After it the game starts normally, whoever starts it.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);
    /// <summary>The same clock wrote it, but it may be set back a little meanwhile.</summary>
    private static readonly TimeSpan ClockSlack = TimeSpan.FromSeconds(5);

    internal static readonly JsonSerializerOptions Format = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public int Version { get; init; }
    /// <summary>Names this request in the loader's result.</summary>
    public string Nonce { get; init; } = "";
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset ExpiresAt { get; init; }
    public string Agent { get; init; } = "";
    public List<string> Plugins { get; init; } = new();
    /// <summary>As the game's -globalProjectDirs:.</summary>
    public List<string> ModDirs { get; init; } = new();
    /// <summary>The save to load once the menu is up.</summary>
    public string? World { get; init; }
    /// <summary>Or the scenario.</summary>
    public string? Scenario { get; init; }
    /// <summary>False: as the game's -forceDisableCrashReporting.</summary>
    public bool CrashReports { get; init; }
    /// <summary>The process that waits for the game. Once it is gone the request is void: the next start may be the player's.</summary>
    public int OwnerPid { get; init; }
    /// <summary>Windows gives a process id to another process later.</summary>
    public DateTimeOffset OwnerStartedAt { get; init; }

    public static LaunchRequest Create(DateTimeOffset now)
    {
        using Process me = Process.GetCurrentProcess();
        return new()
        {
            Version = CurrentVersion,
            Nonce = Guid.NewGuid().ToString("N"),
            CreatedAt = now,
            ExpiresAt = now + Lifetime,
            OwnerPid = me.Id,
            OwnerStartedAt = me.StartTime,
        };
    }

    /// <summary>Whether somebody still waits for the game. Unknown counts as no.</summary>
    public bool OwnerIsAlive()
    {
        try
        {
            using Process owner = Process.GetProcessById(OwnerPid);
            return !owner.HasExited && (owner.StartTime - OwnerStartedAt).Duration() < TimeSpan.FromSeconds(1);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { return false; }
    }

    /// <summary>Why this request must not be followed, or null.</summary>
    public string? Problem(DateTimeOffset now)
    {
        if (Version != CurrentVersion)
            return $"The request has format {Version}, and this loader knows {CurrentVersion}. Run 'se2test setup' again.";
        if (!IsNonce(Nonce))
            return "The request has no proper id.";
        if (CreatedAt > now + ClockSlack)
            return "The request is from the future: the clock was changed.";
        if (ExpiresAt <= CreatedAt || ExpiresAt - CreatedAt > Lifetime)
            return "The request is valid for longer than allowed.";
        if (now >= ExpiresAt)
            return $"The request has expired: the game started {(now - CreatedAt).TotalSeconds:0} s after it was made, and {Lifetime.TotalSeconds:0} s are allowed.";
        if (Plugins == null || ModDirs == null)
            return "The request is incomplete.";
        if (DllProblem(Agent) is { } agent)
            return agent;
        foreach (string plugin in Plugins)
            if (DllProblem(plugin) is { } problem)
                return problem;
        foreach (string dir in ModDirs)
            if ((LaunchFiles.LocalPathProblem(dir) ?? (Directory.Exists(dir) ? null : $"There is no folder {dir}.")) is { } problem)
                return problem;
        if (World != null && Scenario != null)
            return "The request names a world and a scenario.";
        foreach (string? name in new[] { World, Scenario })
            if (name != null && (string.IsNullOrWhiteSpace(name) || name.Length > 260 || name.Any(char.IsControl)))
                return "The request names no proper world.";
        return null;
    }

    public static string? DllProblem(string? path) => LaunchFiles.LocalPathProblem(path)
        // The game itself compares the ending like this.
        ?? (!path!.EndsWith(".dll", StringComparison.Ordinal) ? $"'{path}' does not end in .dll."
            : !File.Exists(path) ? $"There is no file {path}." : null);

    internal static bool IsNonce(string? text) => text is { Length: 32 } && text.All(char.IsAsciiHexDigit);

    /// <summary>Replaces an older request nobody waits for. Throws when somebody does, or the folder is not safe.</summary>
    public void Write(LaunchFiles files)
    {
        if (!Directory.Exists(files.Folder))
            files.Protect();
        if (files.FolderProblem() is { } problem)
            throw new InvalidOperationException(problem);
        // Two at once must not both find the place free.
        using FileStream only = LaunchFile.Lock(Path.Combine(files.Folder, "launch-request.lock"));
        if (LaunchFile.Peek(files.Request) is { Version: CurrentVersion } waiting && waiting.CreatedAt <= CreatedAt + ClockSlack
            && CreatedAt < waiting.ExpiresAt && waiting.OwnerIsAlive())
            throw new InvalidOperationException($"another launch (process {waiting.OwnerPid}) already waits for Steam to start the game. Stop it, or wait until it has ended.");
        // Left behind if a game was killed at the wrong moment.
        foreach (string old in Directory.EnumerateFiles(files.Folder, Path.GetFileName(files.Request) + ".*"))
            LaunchFile.TryDelete(old);
        LaunchFile.TryDelete(files.Result);
        LaunchFile.Replace(files.Request, JsonSerializer.SerializeToUtf8Bytes(this, Format));
    }

    /// <summary>Takes this request back. False when it is not there any more: a loader has it.</summary>
    public bool Withdraw(LaunchFiles files)
    {
        // Another se2test may have replaced it.
        if (LaunchFile.PeekNonce(files.Request) != Nonce)
            return false;
        try
        {
            using FileStream? taken = LaunchFile.Take(files.Request);
            return taken != null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// Takes the waiting request out of the folder, so that nothing else can use it, whatever is wrong with it. Of several
    /// games that try at once only one gets it. All null: there was none.
    /// </summary>
    public static (LaunchRequest? Request, string? Nonce, string? Problem) Claim(LaunchFiles files, Func<DateTimeOffset> now)
    {
        if (!File.Exists(files.Request))
            return default;
        // Somebody else may write here: don't touch anything.
        if (files.FolderProblem() is { } unsafeFolder)
            return (null, null, unsafeFolder);
        try
        {
            using FileStream? taken = LaunchFile.Take(files.Request);
            if (taken == null)
                return default;
            if (LaunchFiles.AccessProblem(new FileInfo(taken.Name)) is { } access)
                return (null, null, access);
            if (taken.Length > MaxBytes)
                return (null, null, $"The request is too large ({taken.Length} bytes).");
            byte[] json = new byte[taken.Length];
            taken.ReadExactly(json);
            string? nonce = LaunchFile.NonceIn(json);
            LaunchRequest? request;
            try { request = JsonSerializer.Deserialize<LaunchRequest>(json, Format); }
            catch (JsonException) { request = null; }
            if (request == null)
                return (null, nonce, "The request can't be read. If se2test was updated, run 'se2test setup' again.");
            string? problem = request.Problem(now())
                ?? (request.OwnerIsAlive() ? null : "The se2test that asked for this run is gone, so nobody waits for it.");
            return problem != null ? (null, nonce, problem) : (request, nonce, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, null, $"The request can't be read: {ex.Message}");
        }
    }
}

public static class LaunchStates
{
    /// <summary>The loader has added the agent.</summary>
    public const string Accepted = "accepted";
    /// <summary>The game goes on without the agent. The message says why.</summary>
    public const string Refused = "refused";
    /// <summary>This copy of the game is not the one that stays. The request is still there for the next one.</summary>
    public const string Waiting = "waiting";
}

/// <summary>The loader's answer to a request.</summary>
public sealed record LaunchResult
{
    public string Nonce { get; init; } = "";
    /// <summary>One of <see cref="LaunchStates"/>.</summary>
    public string State { get; init; } = "";
    public string? Message { get; init; }
    public int Pid { get; init; }

    public void Write(LaunchFiles files) => LaunchFile.Replace(files.Result, JsonSerializer.SerializeToUtf8Bytes(this, LaunchRequest.Format));

    /// <summary>The answer to this request, or null.</summary>
    public static LaunchResult? TryRead(LaunchFiles files, string nonce)
    {
        try
        {
            return File.Exists(files.Result) && JsonSerializer.Deserialize<LaunchResult>(File.ReadAllBytes(files.Result), LaunchRequest.Format) is { } r
                && r.Nonce == nonce ? r : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>
/// What the loader tells the agent inside the game: the request, and how it went. They share no types, only this text in
/// the process.
/// </summary>
public sealed record LoaderStart
{
    private const string Key = "SE2.TestFramework.LoaderStart";

    public LaunchRequest Request { get; init; } = new();
    /// <summary>Plugins that did not load, by path, and why.</summary>
    public Dictionary<string, string> PluginErrors { get; init; } = new();
    /// <summary>What could not be set up. No world is loaded then.</summary>
    public string? Problem { get; init; }

    public void Publish() => AppContext.SetData(Key, JsonSerializer.Serialize(this, LaunchRequest.Format));

    public static void Clear() => AppContext.SetData(Key, null);

    /// <summary>
    /// Plugins of the command line that the loader tried to add for the game, and why one failed. Apart from the rest: there
    /// is no request then.
    /// </summary>
    public static void PublishArgumentErrors(Dictionary<string, string> errors) =>
        AppContext.SetData(Key + ".Arguments", JsonSerializer.Serialize(errors, LaunchRequest.Format));

    public static Dictionary<string, string> ReadArgumentErrors() =>
        AppContext.GetData(Key + ".Arguments") is string json ? JsonSerializer.Deserialize<Dictionary<string, string>>(json, LaunchRequest.Format)! : new();

    /// <summary>Null when the game was started another way.</summary>
    public static LoaderStart? Read() =>
        AppContext.GetData(Key) is string json ? JsonSerializer.Deserialize<LoaderStart>(json, LaunchRequest.Format) : null;
}

/// <summary>Small steps on the exchanged files. A virus scanner can hold a new file for a moment, so they try again.</summary>
internal static class LaunchFile
{
    private const int Tries = 10;

    /// <summary>
    /// Takes the file for good: null when there is none, or another one took it. It is deleted when the stream is closed.
    /// Throws when it stays in use. The rename alone is not enough: Windows opens the file first and then renames whatever
    /// it opened, so two at once can both succeed. Only the last one finds it under its own name, and nobody else can open
    /// it then.
    /// </summary>
    public static FileStream? Take(string file)
    {
        string own = $"{file}.{Guid.NewGuid():N}";
        bool renamed = false;
        for (int i = 1; ; i++)
        {
            try
            {
                if (!renamed)
                    File.Move(file, own);
                renamed = true;
                return new FileStream(own, FileMode.Open, FileAccess.Read, FileShare.None, 4096, FileOptions.DeleteOnClose);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
            catch (Exception ex) when (i < Tries && ex is IOException or UnauthorizedAccessException) { Thread.Sleep(50); }
        }
    }

    public static void Replace(string file, byte[] content)
    {
        // Not "<file>.*": an old one of those is deleted before a new request.
        string temp = Path.Combine(Path.GetDirectoryName(file)!, $"new-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(temp, content);
            for (int i = 1; ; i++)
            {
                try
                {
                    File.Move(temp, file, overwrite: true);
                    return;
                }
                catch (Exception ex) when (i < Tries && ex is IOException or UnauthorizedAccessException) { Thread.Sleep(50); }
            }
        }
        finally { TryDelete(temp); }
    }

    public static bool TryDelete(string file)
    {
        for (int i = 1; ; i++)
        {
            try
            {
                File.Delete(file);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (i == Tries)
                    return false;
                Thread.Sleep(50);
            }
        }
    }

    /// <summary>Only one at a time has it.</summary>
    public static FileStream Lock(string file)
    {
        for (int i = 1; ; i++)
        {
            try { return new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
            catch (Exception ex) when (i < Tries && ex is IOException or UnauthorizedAccessException) { Thread.Sleep(50); }
        }
    }

    /// <summary>The request, unchecked. Null: none, or it can't be read.</summary>
    public static LaunchRequest? Peek(string file)
    {
        try
        {
            return new FileInfo(file) is { Exists: true, Length: <= LaunchRequest.MaxBytes }
                ? JsonSerializer.Deserialize<LaunchRequest>(File.ReadAllBytes(file), LaunchRequest.Format) : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    public static string? PeekNonce(string file)
    {
        try { return new FileInfo(file) is { Exists: true, Length: <= LaunchRequest.MaxBytes } ? NonceIn(File.ReadAllBytes(file)) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Also from a request of another version, so that the answer reaches the se2test that asked.</summary>
    public static string? NonceIn(byte[] json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("nonce", out JsonElement nonce)
                && nonce.ValueKind == JsonValueKind.String && nonce.GetString() is { } text && LaunchRequest.IsNonce(text) ? text : null;
        }
        catch (JsonException) { return null; }
    }
}
