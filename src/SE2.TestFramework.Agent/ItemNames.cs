using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Agent;

/// <summary>Finds an item (or a block type) by what a caller typed, without any game types. Problems are FormatExceptions with close matches.</summary>
internal static class ItemNames
{
    private const int MaxListed = 8;

    /// <summary>GUID, then stable name, then display name; whole names only, any case. A guess could give the wrong item.</summary>
    public static ItemType Resolve(IReadOnlyCollection<ItemType> items, string wanted, string kind = "item", string listedBy = Methods.ItemsTypes)
    {
        wanted = wanted.Trim();
        if (Guid.TryParse(wanted, out Guid id))
            return items.FirstOrDefault(i => Guid.TryParse(i.Id, out Guid g) && g == id)
                ?? throw new FormatException($"No {kind} has the id {wanted}.");

        var matches = items.Where(i => Same(i.Name, wanted)).ToList();
        if (matches.Count == 0)
            matches = items.Where(i => Same(i.DisplayName, wanted)).ToList();
        if (matches.Count == 1)
            return matches[0];
        if (matches.Count > 1)
            throw new FormatException($"{matches.Count} {kind}s are called '{wanted}': {List(matches, withId: true)}. Use the id, or a name only one of them has.");

        var close = Close(items, wanted);
        throw new FormatException($"No {kind} is called '{wanted}'. "
            + (close.Count > 0 ? $"Close matches: {List(close, withId: false)}." : $"{listedBy} lists them."));
    }

    public static bool Matches(ItemType item, string? part) =>
        string.IsNullOrWhiteSpace(part) || Has(item.Name, part.Trim()) || Has(item.DisplayName, part.Trim());

    /// <summary>Names that contain the text come first, then likely typos.</summary>
    private static List<ItemType> Close(IReadOnlyCollection<ItemType> items, string wanted)
    {
        var containing = items.Where(i => Matches(i, wanted)).OrderBy(i => i.Name.Length).ThenBy(i => i.Name, StringComparer.Ordinal);
        int allowed = Math.Max(1, wanted.Length / 3);
        var typos = items
            .Select(i => (Item: i, Distance: Math.Min(Distance(i.Name, wanted), Distance(i.DisplayName, wanted))))
            .Where(x => x.Distance <= allowed)
            .OrderBy(x => x.Distance).ThenBy(x => x.Item.Name, StringComparer.Ordinal)
            .Select(x => x.Item);
        return containing.Concat(typos).Distinct().Take(MaxListed).ToList();
    }

    private static string List(List<ItemType> items, bool withId) =>
        string.Join("; ", items.Take(MaxListed).Select(i =>
            (Same(i.Name, i.DisplayName) || i.DisplayName.Length == 0 ? i.Name : $"{i.Name} (\"{i.DisplayName}\")") + (withId ? $" {i.Id}" : "")))
        + (items.Count > MaxListed ? "; ..." : "");

    private static bool Same(string a, string b) => PlainText.SameName(a, b);
    private static bool Has(string text, string part) => PlainText.HasPart(text, part);

    /// <summary>Levenshtein distance, any case.</summary>
    private static int Distance(string a, string b)
    {
        a = a.ToLowerInvariant();
        b = b.ToLowerInvariant();
        int[] previous = Enumerable.Range(0, b.Length + 1).ToArray();
        var row = new int[b.Length + 1];
        for (int i = 1; i <= a.Length; i++)
        {
            row[0] = i;
            for (int j = 1; j <= b.Length; j++)
                row[j] = Math.Min(Math.Min(row[j - 1], previous[j]) + 1, previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (previous, row) = (row, previous);
        }
        return previous[b.Length];
    }
}
