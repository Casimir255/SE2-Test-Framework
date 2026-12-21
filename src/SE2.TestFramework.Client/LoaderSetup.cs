using System.Text;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Client;

/// <summary>
/// Puts the loader plugin into its folder, and takes it away again. Steam's settings are never read or changed: the user
/// pastes the line there.
/// </summary>
public sealed class LoaderSetup(LaunchFiles files)
{
    public LoaderSetup() : this(LaunchFiles.Default) { }

    public LaunchFiles Files => files;

    /// <summary>The loader project next to the agent's.</summary>
    public static string ProjectDir(string agentDir) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(Path.TrimEndingDirectorySeparator(agentDir)))!, "SE2.TestFramework.Loader");

    /// <summary>Where a Release build puts it.</summary>
    public static string BuiltDll(string agentDir) => Path.Combine(ProjectDir(agentDir), "bin", "Release", LaunchFiles.LoaderName);

    public bool Installed => File.Exists(files.LoaderDll);

    public bool IsSame(string dll) => Installed && File.Exists(dll) && File.ReadAllBytes(dll).AsSpan().SequenceEqual(File.ReadAllBytes(files.LoaderDll));

    /// <summary>Whether the loader's code in this repo changed after the last setup.</summary>
    public bool IsOutdated(string agentDir)
    {
        string loader = ProjectDir(agentDir), protocol = Path.Combine(Path.GetDirectoryName(loader)!, "SE2.TestFramework.Protocol");
        if (!Installed || !Directory.Exists(loader))
            return false;
        DateTime installed = File.GetLastWriteTimeUtc(files.LoaderDll);
        // Its project, and what it compiles in.
        return Directory.EnumerateFiles(loader, "*.cs*").Append(Path.Combine(protocol, "LaunchFiles.cs")).Append(Path.Combine(protocol, "LaunchRequest.cs"))
            .Any(f => File.Exists(f) && File.GetLastWriteTimeUtc(f) > installed);
    }

    /// <summary>Copies the loader. False: this one was there already. Never leaves half a file: the game would not start with it.</summary>
    public bool Install(string dll)
    {
        if (!File.Exists(dll))
            throw new FileNotFoundException($"The loader is not built: {dll}", dll);
        if (LaunchFiles.LocalPathProblem(files.Folder) is { } path)
            throw new LaunchException(path);
        // Only this user may leave requests there.
        if (!Directory.Exists(files.Folder) || files.FolderProblem() != null)
            files.Protect();
        if (files.FolderProblem() is { } problem)
            throw new LaunchException(problem);
        Directory.CreateDirectory(files.LoaderFolder);
        if (LaunchFiles.AccessProblem(new DirectoryInfo(files.LoaderFolder)) is { } access)
            throw new LaunchException(access);
        // With a mark, so that old programs read it as UTF-8 too.
        File.WriteAllText(files.LaunchOptionsFile, files.LaunchOptionsLine + Environment.NewLine, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        if (IsSame(dll))
        {
            Stamp();
            return false;
        }
        string temp = files.LoaderDll + ".new";
        try
        {
            File.Copy(dll, temp, overwrite: true);
            File.Move(temp, files.LoaderDll, overwrite: true);
            Stamp();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new LaunchException($"The loader can't be replaced ({ex.Message.TrimEnd('.')}). The game locks it while it runs: close Space Engineers 2 and run 'se2test setup' again.{(Installed ? " The old loader is still in place." : "")}");
        }
        finally { LaunchFile.TryDelete(temp); }

        // For IsOutdated: a copy keeps the time of the build.
        void Stamp()
        {
            try { File.SetLastWriteTimeUtc(files.LoaderDll, DateTime.UtcNow); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>False: there was nothing to remove.</summary>
    public bool Remove()
    {
        LaunchFile.TryDelete(files.Request);
        LaunchFile.TryDelete(files.Result);
        if (!Directory.Exists(files.LoaderFolder))
            return false;
        try
        {
            // First, so that a locked one leaves everything as it was.
            File.Delete(files.LoaderDll);
            Directory.Delete(files.LoaderFolder, recursive: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new LaunchException($"The loader can't be removed ({ex.Message.TrimEnd('.')}). Close Space Engineers 2 and try again.");
        }
    }

    /// <summary>The last line of the loader's log about a run it accepted, or null.</summary>
    public string? LastRun() => Log().LastOrDefault(l => l.EndsWith(" " + LaunchStates.Accepted, StringComparison.Ordinal));

    public string? LastLine() => Log().LastOrDefault();

    private string[] Log()
    {
        try { return File.Exists(files.LoaderLog) ? File.ReadAllLines(files.LoaderLog) : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
}
