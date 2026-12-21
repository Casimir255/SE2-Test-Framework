using System.Security.AccessControl;
using System.Security.Principal;

namespace SE2.TestFramework.Protocol;

/// <summary>
/// The files se2test and the loader plugin exchange. This file is also compiled into the loader, so that the loader
/// is one DLL: only plain .NET here, and nothing from the rest of this project.
/// </summary>
public sealed class LaunchFiles(string folder)
{
    public const string LoaderName = "SE2.TestFramework.Loader.dll";

    /// <summary>%LOCALAPPDATA%\se2-test-framework</summary>
    public static LaunchFiles Default => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "se2-test-framework"));

    public string Folder { get; } = folder;
    /// <summary>What the next start of the game should do. Used once.</summary>
    public string Request => Path.Combine(Folder, "launch-request.json");
    /// <summary>What the loader made of it.</summary>
    public string Result => Path.Combine(Folder, "launch-result.json");
    public string LoaderFolder => Path.Combine(Folder, "loader");
    public string LoaderDll => Path.Combine(LoaderFolder, LoaderName);
    /// <summary><see cref="LaunchOptionsLine"/> as text, for a console that can't show every name.</summary>
    public string LaunchOptionsFile => Path.Combine(LoaderFolder, "launch-options.txt");
    public string LoaderLog => Path.Combine(LoaderFolder, "loader.log");

    /// <summary>
    /// What the user puts in Steam's Launch Options. The quotes go around the whole argument, as run-game.ps1 does it: a
    /// path with spaces stays one argument, and no backslash comes before the closing quote.
    /// </summary>
    public string LaunchOptionsLine => $"\"-plugins:{LoaderDll}\"";

    /// <summary>Why a request in this folder can't be trusted, or null. A folder that doesn't exist is fine.</summary>
    public string? FolderProblem()
    {
        if (LocalPathProblem(Folder) is { } problem)
            return problem;
        // The game splits its -plugins: argument there.
        if (Folder.Contains(';'))
            return $"{Folder} has a ';' in it, and the game splits plugin paths there.";
        return Directory.Exists(Folder) ? AccessProblem(new DirectoryInfo(Folder)) : null;
    }

    /// <summary>Makes the folder, or its access rights: only this user, administrators and the system may write.</summary>
    public void Protect()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException();
        using WindowsIdentity me = WindowsIdentity.GetCurrent();
        var rights = new DirectorySecurity();
        rights.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (SecurityIdentifier sid in new[] { me.User!, new(WellKnownSidType.LocalSystemSid, null), new(WellKnownSidType.BuiltinAdministratorsSid, null) })
            rights.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        var folder = new DirectoryInfo(Folder);
        if (folder.Exists)
            folder.SetAccessControl(rights);
        else
            folder.Create(rights);
    }

    /// <summary>Not a link, and nobody but this user (and administrators) can write it. Null: fine.</summary>
    public static string? AccessProblem(FileSystemInfo item)
    {
        if (!OperatingSystem.IsWindows())
            return "This only works on Windows.";
        try
        {
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
                return $"{item.FullName} is a link to somewhere else.";
            const AccessControlSections sections = AccessControlSections.Access | AccessControlSections.Owner;
            FileSystemSecurity rights = item is DirectoryInfo dir ? dir.GetAccessControl(sections) : ((FileInfo)item).GetAccessControl(sections);
            using WindowsIdentity me = WindowsIdentity.GetCurrent();
            var trusted = new HashSet<string> { me.User!.Value, "S-1-5-18", "S-1-5-32-544" }; // the system, administrators
            if (rights.GetOwner(typeof(SecurityIdentifier))?.Value is not { } owner || !trusted.Contains(owner))
                return $"{item.FullName} belongs to another user.";
            trusted.UnionWith(["S-1-3-0", "S-1-3-4"]); // whoever creates or owns a file
            const FileSystemRights write = FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.Delete
                | FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
            const int genericWriteOrAll = 0x50000000;
            foreach (AuthorizationRule entry in rights.GetAccessRules(true, true, typeof(SecurityIdentifier)))
                if (entry is FileSystemAccessRule { AccessControlType: AccessControlType.Allow } rule
                    && ((rule.FileSystemRights & write) != 0 || ((int)rule.FileSystemRights & genericWriteOrAll) != 0)
                    && !trusted.Contains(rule.IdentityReference.Value))
                    return $"Others than you can change {item.FullName} ({rule.IdentityReference.Value}).";
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SystemException)
        {
            return $"Can't check who may write {item.FullName}: {ex.Message}";
        }
    }

    /// <summary>Why this is not a plain full path on a drive of this computer, or null.</summary>
    public static string? LocalPathProblem(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "A path is empty.";
        // C:\..., so no network path, no \\?\ and no "current folder of the drive". A second ':' is a hidden stream.
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] is not ('\\' or '/')
            || path.IndexOf(':', 2) >= 0 || path.Any(char.IsControl) || path.Contains('"'))
            return $"'{path}' is not a full path on this computer.";
        try
        {
            if (!Path.GetFullPath(path).Equals(path.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase))
                return $"'{path}' is not a plain full path.";
            if (new DriveInfo(path[..1]).DriveType == DriveType.Network)
                return $"'{path}' is on a network drive.";
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            return $"'{path}' can't be used: {ex.Message}";
        }
        return null;
    }
}
