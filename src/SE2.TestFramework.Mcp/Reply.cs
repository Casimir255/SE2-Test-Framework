using System.Text.Json;
using System.Text.Json.Nodes;

namespace SE2.TestFramework.Mcp;

/// <summary>Tool results: compact JSON text.</summary>
internal static class Reply
{
    /// <summary><paramref name="more"/> says that a list is not complete.</summary>
    public static string Json(object? value, string? more = null)
    {
        if (more == null || value == null)
            return JsonSerializer.Serialize(value, Protocol.Json.Options);
        JsonNode node = JsonSerializer.SerializeToNode(value, Protocol.Json.Options)!;
        node["more"] = more;
        return node.ToJsonString(Protocol.Json.Options);
    }

    /// <summary>Null when all are shown.</summary>
    public static string? More(int shown, int total) =>
        shown < total ? $"Showing {shown} of {total}. Raise limit or narrow the search." : null;

    /// <summary>The first entries of a list the agent sends whole.</summary>
    public static string List<T>(IEnumerable<T> all, Func<T, bool> wanted, int limit)
    {
        List<T> matches = [.. all.Where(wanted)];
        List<T> shown = [.. matches.Take(limit)];
        return Json(new { Entries = shown, Total = matches.Count }, More(shown.Count, matches.Count));
    }
}
