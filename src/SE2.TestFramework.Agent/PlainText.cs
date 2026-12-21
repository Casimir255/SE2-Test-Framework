namespace SE2.TestFramework.Agent;

/// <summary>The game writes "Battery 1.5 m" with a no-break space, which nobody types. Names go out, and are compared, with normal ones.</summary>
internal static class PlainText
{
    public static string Plain(this string text) => text.Replace('\u00A0', ' ').Replace('\u202F', ' ').Replace('\u2009', ' ');

    public static bool SameName(string? a, string? b) =>
        a != null && b != null && a.Plain().Trim().Equals(b.Plain().Trim(), StringComparison.OrdinalIgnoreCase);

    public static bool HasPart(string? text, string part) => text != null && text.Plain().Contains(part.Plain(), StringComparison.OrdinalIgnoreCase);
}
