namespace SE2.TestFramework.Protocol;

public enum SelectorKind
{
    /// <summary>Session-local entity id, "index:version" (changes between world loads).</summary>
    Id,
    /// <summary>Grid display name or player name (case-insensitive, exact).</summary>
    Name,
    /// <summary>The local player's controlled entity ("player:local").</summary>
    LocalPlayer,
}

/// <summary>
/// Names one entity in a way tests can write down: <c>id:45:1</c>, <c>name:Blue Ship</c> or
/// <c>player:local</c>. A bare <c>45:1</c> is an id; any other bare text is a name.
/// Sent over the wire as the plain string.
/// </summary>
public sealed record EntitySelector(SelectorKind Kind, string Value)
{
    public static readonly EntitySelector LocalPlayer = new(SelectorKind.LocalPlayer, "local");

    public static EntitySelector Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new FormatException("Empty entity selector.");
        text = text.Trim();
        int colon = text.IndexOf(':');
        if (colon > 0)
        {
            string prefix = text[..colon].ToLowerInvariant();
            string rest = text[(colon + 1)..].Trim().Trim('"');
            switch (prefix)
            {
                case "id":
                    return IsId(rest) ? new(SelectorKind.Id, rest) : throw new FormatException($"'{rest}' is not an entity id (expected index:version, e.g. 45:1).");
                case "name":
                    return rest.Length > 0 ? new(SelectorKind.Name, rest) : throw new FormatException("name: needs a name.");
                case "player":
                    return rest.Equals("local", StringComparison.OrdinalIgnoreCase) ? LocalPlayer : throw new FormatException("Only player:local is supported.");
            }
        }
        return IsId(text) ? new(SelectorKind.Id, text) : new(SelectorKind.Name, text.Trim('"'));
    }

    public static bool TryParse(string text, out EntitySelector? selector)
    {
        try { selector = Parse(text); return true; }
        catch (FormatException) { selector = null; return false; }
    }

    private static bool IsId(string s)
    {
        int c = s.IndexOf(':');
        return c > 0 && c < s.Length - 1 && uint.TryParse(s[..c], out _) && uint.TryParse(s[(c + 1)..], out _);
    }

    public override string ToString() => Kind switch
    {
        SelectorKind.Id => $"id:{Value}",
        SelectorKind.Name => $"name:{Value}",
        _ => "player:local",
    };
}
