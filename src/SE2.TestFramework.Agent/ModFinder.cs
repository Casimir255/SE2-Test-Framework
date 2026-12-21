using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Agent;

/// <summary>Picks the mods a caller named out of those on this computer (no game types; linked into the tests).</summary>
public static class ModFinder
{
    /// <summary>
    /// One mod per wanted text, in that order: its project id, Workshop id or name (any case), optionally with
    /// "local:" or "workshop:" in front. Returns the instances from <paramref name="known"/>. Unknown, ambiguous and
    /// unavailable mods are errors, so nothing is loaded with a wrong mod list.
    /// </summary>
    public static List<ModInfo> Resolve(IReadOnlyCollection<ModInfo> known, IEnumerable<string> wanted)
    {
        var picked = new List<ModInfo>();
        foreach (string text in wanted)
        {
            ModInfo mod = Find(known, text.Trim());
            if (picked.Any(p => ReferenceEquals(p, mod)))
                continue;
            if (picked.FirstOrDefault(p => p.Id == mod.Id) is { } same)
                throw new RpcException(ErrorCodes.InvalidParams, $"{Describe(same)} and {Describe(mod)} are the same project: pick one.");
            picked.Add(mod);
        }
        return picked;
    }

    private static ModInfo Find(IReadOnlyCollection<ModInfo> known, string text)
    {
        string wanted = text;
        IEnumerable<ModInfo> candidates = known;
        foreach (string source in new[] { ContentSources.Local, ContentSources.Workshop })
            if (text.StartsWith(source + ":", StringComparison.OrdinalIgnoreCase))
            {
                wanted = text[(source.Length + 1)..].Trim();
                candidates = known.Where(m => m.Source == source);
                break;
            }

        // An id wins over a mod that happens to be named like it.
        var found = candidates.Where(m => Same(m.Id, wanted) || Same(m.WorkshopId, wanted)).ToList();
        if (found.Count == 0)
            found = candidates.Where(m => Same(m.Name, wanted)).ToList();

        return found switch
        {
            [] => throw new RpcException(ErrorCodes.NotFound, $"No mod '{text}' on this computer. See mods.list."),
            [{ Problem: null } mod] => mod,
            [var mod] => throw new RpcException(ErrorCodes.InvalidParams, $"{Describe(mod)} can't be loaded: {mod.Problem}"),
            _ => throw new RpcException(ErrorCodes.InvalidParams,
                $"'{text}' is ambiguous: {string.Join(", ", found.Select(Describe))}. Use the id, with local: or workshop: in front if needed."),
        };
    }

    public static string Describe(ModInfo mod) =>
        $"{mod.Source} mod '{mod.Name}' ({(mod.WorkshopId is { } item ? $"item {item}" : mod.Id)})";

    private static bool Same(string? a, string b) => b.Equals(a, StringComparison.OrdinalIgnoreCase);
}
