using System.ComponentModel;
using ModelContextProtocol.Server;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Mcp.Tools;

public enum SeatAction { Sit, Stand }

/// <summary>The local player, and characters.</summary>
internal sealed class PlayerTools(GameSession game)
{
    [McpServerTool(Name = "player_get", ReadOnly = true)]
    [Description("The local player: name, character, position, seat and its grid.")]
    public async Task<string> Get(CancellationToken ct)
    {
        using var client = game.Connect();
        return Reply.Json(await client.GetPlayerAsync(ct));
    }

    [McpServerTool(Name = "player_teleport", Destructive = false)]
    [ChangesWorld]
    [Description("Moves the local player (with its ship, if seated) to a point or an entity.")]
    public async Task<string> Teleport(
        [Description("World position \"x,y,z\"")] string? position = null,
        [Description("Or an entity's selector")] string? entity = null,
        [Description("Added to the destination, \"x,y,z\", world axes. Use it to not land inside the entity")] string? offset = null,
        CancellationToken ct = default)
    {
        if ((position == null) == (entity == null))
            throw new ToolException("Give either position or entity.");
        Vec3? to = Args.Vector(position, "position"), by = Args.Vector(offset, "offset");
        using var client = game.Connect();
        return Reply.Json(to == null
            ? await client.TeleportPlayerToAsync(entity!, by, ct)
            : await client.TeleportPlayerAsync(EnvironmentMath.Add(to, by ?? Vec3.Zero), ct: ct));
    }

    [McpServerTool(Name = "player_seat", Destructive = false)]
    [ChangesWorld]
    [Description("Seats the local player in a cockpit or seat, from any distance, or makes it stand up.")]
    public async Task<string> Seat(
        [Description("sit needs block")] SeatAction action,
        [Description(Args.Block)] string? block = null,
        [Description(Args.Cell)] string? cell = null,
        [Description(Args.Name)] string? name = null,
        CancellationToken ct = default)
    {
        if (action == SeatAction.Stand && (block ?? cell ?? name) != null)
            throw new ToolException("stand takes no block.");
        BlockRef? seat = action == SeatAction.Stand ? null : Args.BlockRef(block ?? throw new ToolException("sit needs block."), cell, name);
        using var client = game.Connect();
        return Reply.Json(seat == null ? await client.StandAsync(ct) : await client.SitAsync(seat, ct));
    }

    [McpServerTool(Name = "player_respawn", Destructive = true)]
    [ChangesWorld]
    [Description("Respawns the dead local player and waits for the new character. The game also does it by itself after some seconds.")]
    public async Task<string> Respawn(
        [Description("Where, \"x,y,z\" (default: the game's choice)")] string? position = null,
        [Description("Kill a living character first; without it, a living player is an error")] bool force = false,
        CancellationToken ct = default)
    {
        Vec3? at = Args.Vector(position, "position");
        using var client = game.Connect();
        return Reply.Json(await client.RespawnPlayerAsync(at, force, ct));
    }

    [McpServerTool(Name = "character_get", ReadOnly = true)]
    [Description("A character's health, energy, oxygen, hydrogen, movement, jetpack, dampeners and seat.")]
    public async Task<string> Character([Description(Args.Character)] string? character = null, CancellationToken ct = default)
    {
        using var client = game.Connect();
        return Reply.Json(await client.GetCharacterAsync(character, ct));
    }

    [McpServerTool(Name = "character_set", Destructive = false, Idempotent = true)]
    [ChangesWorld]
    [Description("Changes a character's values or switches its jetpack. What is left out stays. character_get shows each maximum.")]
    public async Task<string> SetCharacter(
        [Description(Args.Character)] string? character = null,
        [Description("Above 0")] double? health = null,
        [Description("Suit energy")] double? energy = null,
        [Description("Suit oxygen")] double? oxygen = null,
        [Description("Jetpack fuel")] double? hydrogen = null,
        [Description("Jetpack on or off")] bool? jetpack = null,
        CancellationToken ct = default)
    {
        bool values = (health ?? energy ?? oxygen ?? hydrogen) != null;
        if (!values && jetpack == null)
            throw new ToolException("Give health, energy, oxygen, hydrogen or jetpack.");
        var set = new CharacterSetParams { Character = Args.OptionalSelector(character), Health = health, Energy = energy, Oxygen = oxygen, Hydrogen = hydrogen };
        using var client = game.Connect();
        return Reply.Json(new
        {
            Character = values ? await client.SetCharacterAsync(set, ct) : null,
            Jetpack = jetpack != null ? await client.CharacterJetpackAsync(jetpack, character, ct) : null,
        });
    }

    [McpServerTool(Name = "character_kill", Destructive = true)]
    [ChangesWorld]
    [Description("Kills a character. A dead player respawns by itself after some seconds.")]
    public async Task<string> Kill([Description(Args.Character)] string? character = null, CancellationToken ct = default)
    {
        using var client = game.Connect();
        return Reply.Json(await client.KillCharacterAsync(character, ct));
    }
}
