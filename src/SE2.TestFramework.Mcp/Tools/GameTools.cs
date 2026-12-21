using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using SE2.TestFramework.Client;
using SE2.TestFramework.Protocol;
using PingResult = SE2.TestFramework.Protocol.PingResult;

namespace SE2.TestFramework.Mcp.Tools;

/// <summary>Starting and closing the game, its state, and pictures of it.</summary>
internal sealed class GameTools(GameSession game)
{
    /// <summary>Larger pictures are only named, not sent.</summary>
    private const long MaxImageBytes = 4_000_000;

    [McpServerTool(Name = "game_status", ReadOnly = true)]
    [Description("Whether the game runs, its version, the loaded world and features that are off. Start here.")]
    public async Task<string> Status(CancellationToken ct)
    {
        using Se2Client? client = game.TryConnect();
        if (client == null)
            return Reply.Json(new { GameRunning = game.IsGameRunning(), AgentConnected = false, game.Launching, LastLaunch = game.LaunchProblem, game.LaunchWarnings, Message = game.NotConnected });
        try
        {
            return await Status(client, ct);
        }
        catch (Se2RpcException ex) when (ex.Code != ErrorCodes.Unauthorized)
        {
            return Reply.Json(new { GameRunning = true, AgentConnected = false, game.Launching, Message = "The game runs, but its agent does not answer. It may be starting, closing or stuck: try again in a while." });
        }
    }

    private async Task<string> Status(Se2Client client, CancellationToken ct)
    {
        PingResult ping = await client.PingAsync(ct);
        WorldStateResult world = await client.GetWorldStateAsync(ct);
        return Reply.Json(new
        {
            GameRunning = true,
            AgentConnected = true,
            Launching = game.Launching ? true : (bool?)null,
            LastLaunch = game.LaunchProblem,
            game.LaunchWarnings,
            StartedByThisServer = game.StartedHere(client.Endpoint),
            ping.GameVersion,
            ping.AgentVersion,
            World = world,
            FeaturesOff = ping.Features?.Where(f => f.Value != "ON").ToDictionary(f => f.Key, f => f.Value),
        });
    }

    [McpServerTool(Name = "game_launch", Destructive = false)]
    [Description("Opens Space Engineers 2 on the user's PC and waits until its world is loaded. Ask the user first. Unless 'se2test setup' was done, someone has to accept Steam's prompt. Refused while the game runs. The world never autosaves. If the call is cancelled the launch goes on: see game_status.")]
    public async Task<string> Launch(
        [Description("Full paths of plugin DLLs to test")] string[]? plugins = null,
        [Description("Start in a new throwaway world from this scenario (default EmptyWorld)")] string? scenario = null,
        [Description("Or start in this save: its key from catalog")] string? world = null,
        [Description("How long to wait for the game after the build, in seconds (default 300)")] double waitSeconds = 300,
        [Description("Full paths of content mod folders to load the world with")] string[]? mods = null,
        [Description("Start also if a mod's files have errors")] bool skipLint = false,
        [Description("Start with arguments, not through the loader from 'se2test setup'")] bool direct = false,
        CancellationToken ct = default)
    {
        if (waitSeconds is not (>= 10 and <= 1800))
            throw new ToolException("waitSeconds must be 10 to 1800.");
        await game.LaunchAsync(plugins, scenario, world, TimeSpan.FromSeconds(waitSeconds), ct, mods, skipLint, direct);
        using Se2Client client = game.Connect();
        return await Status(client, ct);
    }

    [McpServerTool(Name = "game_close", Destructive = true)]
    [Description("Closes the game without saving. Only works if this server started it, and not while the user has a world of their own open.")]
    public async Task<string> Close(CancellationToken ct)
    {
        await game.CloseAsync(ct);
        return Reply.Json(new { Closed = true });
    }

    [McpServerTool(Name = "screenshot", Destructive = false)]
    [Description("Takes a picture of the game view. Returns it and the file's path.")]
    public async Task<CallToolResult> Screenshot(
        [Description("Full path of a new .jpg or .png file (default: a new .jpg in the framework's screenshots folder)")] string? path = null,
        [Description("Leave out the game's UI")] bool hideUi = false,
        CancellationToken ct = default)
    {
        using Se2Client client = game.Connect();
        ScreenshotResult shot = await client.TakeScreenshotAsync(path ?? Path.ChangeExtension(ScreenshotParams.NewDefaultPath(DateTime.Now), ".jpg"), hideUi, ct);
        byte[]? picture = null;
        string? note = null;
        try
        {
            if (new FileInfo(shot.Path).Length > MaxImageBytes)
                note = "The picture is too large to show here (over 4 MB): open the file, or take a .jpg.";
            else
                picture = await File.ReadAllBytesAsync(shot.Path, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            note = $"The picture was saved, but can't be read: {ex.Message}";
        }
        var text = new TextContentBlock { Text = Reply.Json(new { shot.Path, shot.Size, Note = note }) };
        bool png = Path.GetExtension(shot.Path).Equals(".png", StringComparison.OrdinalIgnoreCase);
        return new CallToolResult
        {
            Content = picture == null ? [text] : [ImageContentBlock.FromBytes(picture, png ? "image/png" : "image/jpeg"), text],
        };
    }
}
