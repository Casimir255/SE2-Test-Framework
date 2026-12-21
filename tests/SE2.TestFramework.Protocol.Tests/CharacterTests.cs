using System.CommandLine;
using System.Text.Json;
using SE2.TestFramework.Cli;
using SE2.TestFramework.Client;
using SE2.TestFramework.Protocol;
using Xunit;

namespace SE2.TestFramework.Protocol.Tests;

// ---------------------------------------------------------------- wire types

public class CharacterMessageTests
{
    private static T RoundTrip<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Json.Options), Json.Options)!;

    [Fact]
    public void State_round_trips_and_leaves_out_what_is_not_there()
    {
        var state = new CharacterState
        {
            Id = "4:1",
            Alive = true,
            Position = new(1, 2, 3),
            Health = new(55.5, 100),
            Energy = new(342, 342),
            Movement = CharacterMovements.Jetpack,
            Jetpack = true,
            Dampeners = DampenerModes.Relative,
            Creative = true,
        };
        Assert.Equal(state, RoundTrip(state));
        var json = JsonSerializer.SerializeToElement(state, Json.Options);
        Assert.Equal(55.5, json.GetProperty("health").GetProperty("value").GetDouble());
        Assert.Equal(100, json.GetProperty("health").GetProperty("max").GetDouble());
        Assert.False(json.TryGetProperty("seatId", out _));
    }

    [Fact]
    public void Respawn_result_round_trips()
    {
        var result = new PlayerRespawnResult { Character = new() { Id = "9:2", Alive = true }, PreviousId = "4:1", Killed = true };
        Assert.Equal(result, RoundTrip(result));
    }

    [Fact]
    public void Set_needs_a_stat()
    {
        Assert.NotNull(new CharacterSetParams().Validate());
        Assert.NotNull(new CharacterSetParams { Character = "4:1" }.Validate());
        Assert.Null(new CharacterSetParams { Health = 1 }.Validate());
        Assert.Null(new CharacterSetParams { Energy = 0 }.Validate());
        Assert.Null(new CharacterSetParams { Oxygen = 0 }.Validate());
        Assert.Null(new CharacterSetParams { Hydrogen = 0 }.Validate());
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1e39)] // no float
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Stats_are_sane_numbers(double bad)
    {
        Assert.NotNull(new CharacterSetParams { Health = bad }.Validate());
        Assert.NotNull(new CharacterSetParams { Health = 50, Energy = bad }.Validate());
        Assert.NotNull(new CharacterSetParams { Oxygen = bad }.Validate());
        Assert.NotNull(new CharacterSetParams { Hydrogen = bad }.Validate());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1e-50)] // 0 once the game stores it as a float
    public void Setting_health_never_kills(double health) =>
        Assert.Contains(Methods.CharacterKill, new CharacterSetParams { Health = health }.Validate());

    [Fact]
    public void Respawn_position_is_finite()
    {
        Assert.Null(new PlayerRespawnParams().Validate());
        Assert.Null(new PlayerRespawnParams { Position = new(1, -2, 3) }.Validate());
        Assert.NotNull(new PlayerRespawnParams { Position = new(1, double.NaN, 3) }.Validate());
    }

    [Fact]
    public async Task Client_refuses_bad_requests_before_sending()
    {
        using var client = new Se2Client(new EndpointInfo());
        await Assert.ThrowsAsync<ArgumentException>(() => client.SetCharacterAsync(new CharacterSetParams { Health = 0 }));
        await Assert.ThrowsAsync<ArgumentException>(() => client.RespawnPlayerAsync(new Vec3(double.NaN, 0, 0)));
    }
}

// ---------------------------------------------------------------- command line

public class CharacterArgsTests
{
    private static ParseResult Line(params string[] argv) => CommandLine.Parse(argv);

    [Fact]
    public void Character_defaults_to_the_local_player()
    {
        Assert.Equal("character", Line("character").CommandResult.Command.Name);
        Assert.Null(CharacterArgs.Who(Line("character")));
        Assert.Equal("id:5:1", CharacterArgs.Who(Line("character", "5:1")));
        Assert.Equal("name:Some One", CharacterArgs.Who(Line("character", "Some", "One")));

        var kill = Line("character", "kill");
        Assert.Equal("kill", kill.CommandResult.Command.Name);
        Assert.Null(CharacterArgs.Who(kill));
        Assert.Equal("id:5:1", CharacterArgs.Who(Line("character", "kill", "5:1")));
    }

    [Fact]
    public void Set_takes_any_stat()
    {
        Assert.Equal(new CharacterSetParams { Health = 50, Energy = 300.5, Oxygen = 0, Hydrogen = 10 },
            CharacterArgs.Set(Line("character", "set", "--health", "50", "--energy", "300.5", "--oxygen", "0", "--hydrogen", "10")));
        Assert.Equal(new CharacterSetParams { Character = "id:5:1", Health = 1 }, CharacterArgs.Set(Line("character", "set", "5:1", "--health", "1")));
    }

    [Theory]
    [InlineData("character", "set")]
    [InlineData("character", "set", "5:1")]
    [InlineData("character", "set", "--health", "0")]
    [InlineData("character", "set", "--oxygen", "-1")]
    [InlineData("character", "set", "--energy", "NaN")]
    [InlineData("character", "set", "--health", "full")]
    [InlineData("character", "kill", "--health", "1")]
    public void Bad_sets_are_usage_errors(params string[] argv) =>
        Assert.Throws<FormatException>(() => CharacterArgs.Set(Line(argv)));

    [Fact]
    public void Jetpack_reads_or_switches()
    {
        Assert.Equal(new CharacterJetpackParams(), CharacterArgs.Jetpack(Line("character", "jetpack")));
        Assert.Equal(new CharacterJetpackParams { On = true }, CharacterArgs.Jetpack(Line("character", "jetpack", "ON")));
        Assert.Equal(new CharacterJetpackParams { Character = "id:5:1", On = false }, CharacterArgs.Jetpack(Line("character", "jetpack", "5:1", "off")));
        Assert.Equal(new CharacterJetpackParams { Character = "id:5:1" }, CharacterArgs.Jetpack(Line("character", "jetpack", "5:1")));
    }

    [Fact]
    public void Respawn_takes_a_position_and_force()
    {
        var plain = Line("player", "respawn");
        Assert.Equal("respawn", plain.CommandResult.Command.Name);
        Assert.Equal(new PlayerRespawnParams(), CharacterArgs.Respawn(plain));
        Assert.Equal(new PlayerRespawnParams { Position = new(1, -2, 3.5), Force = true },
            CharacterArgs.Respawn(Line("player", "respawn", "--at", "1,-2,3.5", "--force")));
        Assert.Throws<FormatException>(() => Line("player", "respawn", "--at", "1,2"));
    }
}
