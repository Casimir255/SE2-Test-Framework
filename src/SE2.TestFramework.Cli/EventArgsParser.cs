using System.CommandLine;
using SE2.TestFramework.Protocol;
using static SE2.TestFramework.Cli.CommandLine;

namespace SE2.TestFramework.Cli;

/// <summary>Turns the events and screenshot commands' arguments into requests. Problems are FormatExceptions (usage errors).</summary>
internal static class EventArgsParser
{
    public static readonly Option<string> Type = Text("--type", "type",
        $"{string.Join(", ", EventTypes.All)}; or only entity, block or player");
    public static readonly Option<string> Entity = Text("--entity", "selector", "Only events of this entity, block, player, seat or grid");
    public static readonly Option<double?> Limit = Number("--limit", "n", "Print only the newest n (default 100)");
    public static readonly Option<double?> For = Number("--for", "seconds", "How long to wait (default 10)");
    public static readonly Option<bool> NoUi = Flag("--no-ui", "Leave the game's UI out of the picture");

    public static EventsReadParams Read(ParseResult args)
    {
        var p = new EventsReadParams { Type = args.GetValue(Type), Entity = EntityOf(args), Since = SinceOf(args), Limit = args.Whole(Limit, 1) ?? 100 };
        return p.Validate() is { } problem ? throw new FormatException(problem) : p;
    }

    public static EventsWaitParams Wait(ParseResult args)
    {
        double milliseconds = (args.GetValue(For) ?? 10) * 1000;
        if (!(milliseconds >= 1 && milliseconds <= EventsWaitParams.MaxTimeoutMs))
            throw new FormatException($"--for must be more than 0 and at most {EventsWaitParams.MaxTimeoutMs / 1000} seconds.");
        var p = new EventsWaitParams
        {
            Type = args.GetValue(Type) ?? throw new FormatException("events wait needs --type, e.g. --type block.destroyed."),
            Entity = EntityOf(args),
            Since = SinceOf(args),
            TimeoutMs = (int)milliseconds,
        };
        return p.Validate() is { } problem ? throw new FormatException(problem) : p;
    }

    /// <summary>A relative path counts from this command's folder, not the game's.</summary>
    public static ScreenshotParams Screenshot(ParseResult args)
    {
        string path = string.Join(' ', args.Words());
        var p = new ScreenshotParams { Path = path.Length == 0 ? null : Path.GetFullPath(path), HideUi = args.GetValue(NoUi) };
        return p.Validate() is { } problem ? throw new FormatException(problem) : p;
    }

    private static string? EntityOf(ParseResult args) => args.GetValue(Entity) is { } text ? EntitySelector.Parse(text).ToString() : null;

    private static long? SinceOf(ParseResult args) => args.GetValue(SessionArgs.Since) switch
    {
        null => null,
        >= 0 and < 1e15 and var n when n == Math.Floor(n) => (long)n,
        _ => throw new FormatException("--since must be a mark from se2test events mark."),
    };
}
