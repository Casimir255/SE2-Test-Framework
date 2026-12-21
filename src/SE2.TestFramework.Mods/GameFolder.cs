using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SE2.TestFramework.Mods;

/// <summary>Finds the installed game: the SpaceEngineers2 folder that has Game2 and GameData in it.</summary>
public static class GameFolder
{
    private const string SteamAppId = "1133870";

    /// <summary>
    /// The folder of the Steam install, or null. Same search as the agent's tools\find-game.ps1: the Steam folder it
    /// remembered, the registry, Steam's default folders, then every Steam library.
    /// </summary>
    public static string? Find() => SteamFolders().SelectMany(InSteam).FirstOrDefault();

    /// <summary>The game folder for a path a person typed: the SpaceEngineers2 folder or its Game2 folder. Null if it is neither.</summary>
    public static string? At(string path)
    {
        path = Path.GetFullPath(path);
        return new[] { path, Path.GetDirectoryName(path) }.FirstOrDefault(p => p != null
            && File.Exists(Path.Combine(p, "Game2", "Game2.Simulation.dll")) && Directory.Exists(Path.Combine(p, "GameData")));
    }

    private static IEnumerable<string> InSteam(string steam)
    {
        var libraries = new List<string> { steam };
        string list = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (File.Exists(list))
            libraries.AddRange(Regex.Matches(File.ReadAllText(list), "\"path\"\\s+\"([^\"]+)\"").Select(m => m.Groups[1].Value.Replace(@"\\", @"\")));
        foreach (string library in libraries)
        {
            string manifest = Path.Combine(library, "steamapps", $"appmanifest_{SteamAppId}.acf");
            if (!File.Exists(manifest))
                continue;
            Match dir = Regex.Match(File.ReadAllText(manifest), "\"installdir\"\\s+\"([^\"]+)\"");
            if (At(Path.Combine(library, "steamapps", "common", dir.Success ? dir.Groups[1].Value : "SpaceEngineers2")) is { } game)
                yield return game;
        }
    }

    private static IEnumerable<string> SteamFolders()
    {
        string remembered = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "prototype-engineers", "steam-path.txt");
        if (File.Exists(remembered))
            yield return File.ReadAllText(remembered).Trim();
        if (OperatingSystem.IsWindows())
            foreach (string folder in Registered())
                yield return folder;
        foreach (var root in new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles })
            yield return Path.Combine(Environment.GetFolderPath(root), "Steam");
    }

    [SupportedOSPlatform("windows")]
    private static IEnumerable<string> Registered() =>
        new[] { (@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath"), (@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"), (@"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam", "InstallPath") }
            .Select(k => Registry.GetValue(k.Item1, k.Item2, null) as string).OfType<string>().Select(p => p.Replace('/', '\\'));
}
