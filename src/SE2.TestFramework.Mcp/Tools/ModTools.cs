using System.ComponentModel;
using ModelContextProtocol.Server;
using SE2.TestFramework.Mods;

namespace SE2.TestFramework.Mcp.Tools;

/// <summary>Testing content mods.</summary>
internal sealed class ModTools(GameSession game)
{
    [McpServerTool(Name = "mod_check", Destructive = false)]
    [ChangesWorld]
    [Description("Tests a content mod in a throwaway world: every definition loaded, every block built and working, every item usable, no errors logged. Start the game with it first: game_launch with mods.")]
    public async Task<string> Check([Description("Full path of the mod's folder")] string folder, CancellationToken ct)
    {
        if (!Path.IsPathFullyQualified(folder))
            throw new ToolException($"'{folder}' is not a full path.");
        using var client = game.Connect();
        try
        {
            return Reply.Json((await ModCheck.RunAsync(client, folder, ct: ct)).ToJson());
        }
        catch (ModException ex)
        {
            // It names the CLI's commands.
            throw new ToolException(ex.Message.Replace("se2test launch --mod", "game_launch with mods").Replace("se2test sim resume", "sim with action resume"));
        }
    }
}
