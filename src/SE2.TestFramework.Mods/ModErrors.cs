using System.Text.RegularExpressions;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Mods;

internal enum Blame
{
    /// <summary>Says nothing about the mod.</summary>
    None,
    /// <summary>Has the mod's name in it, or a file's that another project has too. Not enough to fail it.</summary>
    Unclear,
    /// <summary>About the mod.</summary>
    Mod,
}

/// <summary>Whether an error the game logged is about a mod. Doesn't need the game.</summary>
internal sealed partial class ModErrors
{
    private readonly ModFolder _mod;
    private readonly List<string> _files;
    private readonly List<string> _names;

    public ModErrors(ModFolder mod)
    {
        _mod = mod;
        _files = [.. mod.Definitions.Select(d => InRoot(d.File)).Distinct()];
        _names = [.. new[] { mod.Name ?? "", Path.GetFileName(mod.Folder) }.Where(n => n.Length > 0).Distinct()];
    }

    /// <summary>What the agent looks for in the log. The definitions' GUIDs always count.</summary>
    public List<string> Mentions => [_mod.ProjectId.ToString()!, _mod.Folder, .. _names, .. _files];

    /// <summary>The path without Assets or Content in front, as the game knows the file.</summary>
    private static string InRoot(string file) => Slashes(file[(file.IndexOfAny(['\\', '/']) + 1)..]);

    private static string Slashes(string text) => text.Replace(@"\\", "/").Replace('\\', '/');

    /// <summary>Whether the message is about this definition.</summary>
    public bool Names(string message, ModDefinition definition)
    {
        if (definition.Guid != Guid.Empty && ModMentions.Has(message, definition.Guid.ToString()))
            return true;
        if (Of(message) != Blame.Mod)
            return false;
        string rest = WithoutOthers(message, out bool others);
        return ModMentions.Has(rest, InRoot(definition.File))
            || !others && definition is { IsOverride: true, BaseGuid: { } changed } && ModMentions.Has(rest, changed.ToString());
    }

    /// <summary>
    /// GUIDs of the mod's own, its project id and its folder are only the mod's. Another mod can have the same names and
    /// relative paths, and the game's own definitions log the GUIDs an override changes: those count when no other
    /// project's file is in the message.
    /// </summary>
    public Blame Of(string message)
    {
        if (ModMentions.Has(message, _mod.ProjectId.ToString()!) || ModMentions.Has(message, _mod.Folder)
            || _mod.Definitions.Any(d => d.Guid != Guid.Empty && ModMentions.Has(message, d.Guid.ToString()))
            || Paths().Matches(Slashes(message)).Any(p => IsNamedOwn(p.Value)))
            return Blame.Mod;
        string rest = WithoutOthers(message, out bool others);
        if (_files.Any(f => ModMentions.Has(rest, f)) || _mod.Definitions.Any(d => d.IsOverride && d.BaseGuid is { } changed && ModMentions.Has(rest, changed.ToString())))
            return others ? Blame.Unclear : Blame.Mod;
        return _names.Any(n => ModMentions.Has(rest, n)) ? Blame.Unclear : Blame.None;
    }

    /// <summary>The message without the paths of files that belong to another project.</summary>
    private string WithoutOthers(string message, out bool others)
    {
        bool found = false;
        string rest = Paths().Replace(Slashes(message), p =>
        {
            if (ModMentions.Has(p.Value, _mod.Folder) || ModMentions.Has(p.Value, _mod.ProjectId.ToString()!) || IsNamedOwn(p.Value) || IsBare(p.Value))
                return p.Value;
            found = true;
            return " ";
        });
        others = found;
        return rest;
    }

    /// <summary>MyMod/Items/A.def: the mod's name, and then one of its files.</summary>
    private bool IsNamedOwn(string path)
    {
        int slash = path.IndexOf('/');
        string file = path[(slash + 1)..];
        foreach (string root in new[] { "Assets/", "Content/" })
            if (file.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                file = file[root.Length..];
        return _names.Any(n => IsLastWord(path[..slash], n)) && _files.Any(f => file.StartsWith(f, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Items/A.def with nothing in front but words of the sentence.</summary>
    private bool IsBare(string path) =>
        _files.Any(f => path.IndexOf(f, StringComparison.OrdinalIgnoreCase) is >= 0 and var at && !path[..at].Contains('/') && (at == 0 || path[at - 1] == ' '));

    private static bool IsLastWord(string text, string word) =>
        text.EndsWith(word, StringComparison.OrdinalIgnoreCase) && (text.Length == word.Length || text[^(word.Length + 1)] == ' ');

    /// <summary>
    /// Paths of files, with forward slashes. Spaces are part of a path until something like ".def " ends it. Code files
    /// are from stack traces.
    /// </summary>
    [GeneratedRegex("""(?:\b[A-Za-z]:/)?(?:(?:(?!\.\w+[\s:,;])[^/:*?"<>|'\r\n\t(),;\[\]])+/)+[^/:*?"<>|'\r\n\t(),;\[\]]*?\.(?!(?:cs|dll|exe|pdb|log)\b)\w+(?:\.\w+)*(?![\w/])""")]
    private static partial Regex Paths();
}

/// <summary>Keeps a result readable when the game logs the same thing again and again.</summary>
internal static class LogLines
{
    private const int Kept = 5, MaxLine = 400, MaxText = 2500;

    /// <summary>The first lines of a message: the rest is a stack trace.</summary>
    public static string Short(string message)
    {
        string text = string.Join(" ", message.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("at ", StringComparison.Ordinal)).Take(3));
        return Cut(text, MaxLine);
    }

    /// <summary>Each text once, with how often it came, and only the first few.</summary>
    public static List<string> Group(IEnumerable<string> texts)
    {
        var groups = texts.GroupBy(t => t).Select(g => g.Count() == 1 ? g.Key : $"{g.Key} ({g.Count()} times)").ToList();
        return groups.Count <= Kept ? groups : [.. groups.Take(Kept), $"and {groups.Count - Kept} more"];
    }

    public static string Join(IEnumerable<string> texts) => Cut(string.Join("; ", Group(texts)), MaxText);

    private static string Cut(string text, int length) => text.Length <= length ? text : text[..length] + "...";
}
