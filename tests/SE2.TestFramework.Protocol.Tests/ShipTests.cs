using System.CommandLine;
using System.Text.Json;
using SE2.TestFramework.Cli;
using SE2.TestFramework.Client;
using SE2.TestFramework.Protocol;
using Xunit;

namespace SE2.TestFramework.Protocol.Tests;

// ---------------------------------------------------------------- axes

public class ShipAxesTests
{
    [Fact]
    public void Directions_map_to_the_grid_axes()
    {
        Assert.Equal(new Vec3(0, 0, -1), ShipAxes.Move(new() { Forward = 1 }));
        Assert.Equal(new Vec3(0, 0, 1), ShipAxes.Move(new() { Backward = 1 }));
        Assert.Equal(new Vec3(-1, 0, 0), ShipAxes.Move(new() { Left = 1 }));
        Assert.Equal(new Vec3(1, 0, 0), ShipAxes.Move(new() { Right = 1 }));
        Assert.Equal(new Vec3(0, 1, 0), ShipAxes.Move(new() { Up = 1 }));
        Assert.Equal(new Vec3(0, -1, 0), ShipAxes.Move(new() { Down = 1 }));
    }

    private static Vec3 Cross(Vec3 a, Vec3 b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    /// <summary>A point p on a body turning at w moves along w x p.</summary>
    [Fact]
    public void Turns_go_the_way_their_names_say()
    {
        Vec3 nose = ShipAxes.Move(new() { Forward = 1 });
        Vec3 rightSide = ShipAxes.Move(new() { Right = 1 });
        Assert.True(Cross(ShipAxes.ToAngular(new(1, 0, 0)), nose).Y > 0, "pitch + lifts the nose");
        Assert.True(Cross(ShipAxes.ToAngular(new(0, 1, 0)), nose).X > 0, "yaw + moves the nose right");
        Assert.True(Cross(ShipAxes.ToAngular(new(0, 0, 1)), rightSide).Y < 0, "roll + lowers the right side");
    }

    [Fact]
    public void Turn_rates_survive_the_round_trip()
    {
        var turn = new TurnRate(0.25, -0.5, 0.75);
        Assert.Equal(turn, ShipAxes.FromAngular(ShipAxes.ToAngular(turn)));
        // No "-0" in the output.
        Assert.Equal("""{"pitch":0,"yaw":0,"roll":0}""", JsonSerializer.Serialize(ShipAxes.FromAngular(Vec3.Zero), Json.Options));
    }

    [Fact]
    public void Thrust_is_named_by_where_it_pushes()
    {
        var d = ShipAxes.Directions(positive: new(1, 2, 3), negative: new(4, 5, 6));
        Assert.Equal(new SixDirections { Right = 1, Up = 2, Backward = 3, Left = 4, Down = 5, Forward = 6 }, d);
    }

    [Fact]
    public void Missing_thrust_is_named()
    {
        var onlyForward = new SixDirections { Forward = 1000 };
        Assert.Empty(ShipAxes.WithoutThrust(ShipAxes.Move(new() { Forward = 1 }), onlyForward));
        Assert.Empty(ShipAxes.WithoutThrust(Vec3.Zero, new()));
        Assert.Equal(["backward", "left", "up"], ShipAxes.WithoutThrust(ShipAxes.Move(new() { Backward = 1, Left = 0.1, Up = 1 }), onlyForward));
        Assert.Equal(["right", "down"], ShipAxes.WithoutThrust(ShipAxes.Move(new() { Right = 1, Down = 1 }), onlyForward));
    }
}

// ---------------------------------------------------------------- wire types

public class ShipMessageTests
{
    private static readonly ShipControlParams Forward = new() { Grid = "name:Ship", Move = new(0, 0, -1) };

    private static T RoundTrip<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Json.Options), Json.Options)!;

    [Fact]
    public void Control_params_round_trip()
    {
        var p = Forward with { Rotate = new(0.1, 0.2, 0.3), Ticks = 120 };
        Assert.Equal(p, RoundTrip(p));

        var read = JsonSerializer.Deserialize<ShipControlParams>("""{"grid":"1:1","move":{"x":0,"y":0.5,"z":-1}}""", Json.Options)!;
        Assert.Equal(new Vec3(0, 0.5, -1), read.Move);
        Assert.Null(read.Rotate);
        Assert.Equal(60, read.Ticks);
        Assert.Null(read.Validate());
    }

    [Fact]
    public void Control_needs_a_grid_and_an_input()
    {
        Assert.Null(Forward.Validate());
        Assert.Null(new ShipControlParams { Grid = "1:1", Rotate = TurnRate.Zero }.Validate());
        Assert.NotNull(new ShipControlParams { Grid = "1:1" }.Validate());
        Assert.NotNull((Forward with { Grid = " " }).Validate());
        Assert.NotNull((Forward with { Grid = null! }).Validate());
    }

    [Theory]
    [InlineData(1.001)]
    [InlineData(-1.001)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Move_stays_within_one(double bad)
    {
        Assert.NotNull((Forward with { Move = new(bad, 0, 0) }).Validate());
        Assert.NotNull((Forward with { Move = new(0, bad, 0) }).Validate());
        Assert.NotNull((Forward with { Move = new(0, 0, bad) }).Validate());
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(double.NaN)]
    [InlineData(double.NegativeInfinity)]
    public void Turn_rates_are_sane_numbers(double bad)
    {
        Assert.NotNull((Forward with { Rotate = new(bad, 0, 0) }).Validate());
        Assert.NotNull((Forward with { Rotate = new(0, bad, 0) }).Validate());
        Assert.NotNull((Forward with { Rotate = new(0, 0, bad) }).Validate());
    }

    [Fact]
    public void Ticks_have_a_maximum()
    {
        Assert.Null((Forward with { Ticks = 1 }).Validate());
        Assert.Null((Forward with { Ticks = ShipControlParams.MaxTicks }).Validate());
        Assert.NotNull((Forward with { Ticks = 0 }).Validate());
        Assert.NotNull((Forward with { Ticks = ShipControlParams.MaxTicks + 1 }).Validate());
        Assert.True(ShipControlParams.LongestRun(ShipControlParams.MaxTicks) > TimeSpan.FromSeconds(ShipControlParams.MaxTicks / 60.0));
    }

    [Fact]
    public void State_round_trips_and_leaves_out_what_is_not_there()
    {
        var state = new ShipStateResult
        {
            GridId = "4:1",
            Mass = 1234.5,
            Dampeners = DampenerModes.Relative,
            Thrust = new() { Forward = 10 },
            Control = new() { Move = new(0, 0, -1), TicksHeld = 5, TicksRequested = 60 },
        };
        Assert.Equal(state, RoundTrip(state));
        Assert.False(JsonSerializer.SerializeToElement(state, Json.Options).TryGetProperty("pilot", out _));
    }

    [Fact]
    public async Task Client_refuses_bad_requests_before_sending()
    {
        using var client = new Se2Client(new EndpointInfo());
        await Assert.ThrowsAsync<ArgumentException>(() => client.ControlShipAsync(Forward with { Move = new(double.NaN, 0, 0) }));
        await Assert.ThrowsAsync<ArgumentException>(() => client.SitAsync(new BlockRef()));
    }
}

// ---------------------------------------------------------------- command line

public class ShipArgsTests
{
    private static ParseResult Line(params string[] argv) => CommandLine.Parse(argv);

    [Fact]
    public void Move_takes_directions_and_turns()
    {
        var args = Line("ship", "move", "Blue", "Ship", "--forward", "1", "--up", "0.25", "--yaw", "-0.5", "--ticks", "120");
        Assert.Equal("move", args.CommandResult.Command.Name);
        Assert.Equal(new ShipControlParams { Grid = "name:Blue Ship", Move = new(0, 0.25, -1), Rotate = new(0, -0.5, 0), Ticks = 120 }, ShipArgs.Move(args));

        var turnOnly = ShipArgs.Move(Line("ship", "move", "5:1", "--roll", "1"));
        Assert.Null(turnOnly.Move);
        Assert.Equal(new TurnRate(0, 0, 1), turnOnly.Rotate);
        Assert.Equal(ShipControlParams.DefaultTicks, turnOnly.Ticks);
    }

    [Theory]
    [InlineData("ship", "move", "5:1")]
    [InlineData("ship", "move", "--forward", "1")]
    [InlineData("ship", "move", "5:1", "--forward", "2")]
    [InlineData("ship", "move", "5:1", "--forward", "-1")]
    [InlineData("ship", "move", "5:1", "--forward", "NaN")]
    [InlineData("ship", "move", "5:1", "--forward", "1", "--backward", "1")]
    [InlineData("ship", "move", "5:1", "--left", "1", "--right", "0")]
    [InlineData("ship", "move", "5:1", "--up", "1", "--down", "1")]
    [InlineData("ship", "move", "5:1", "--yaw", "NaN")]
    [InlineData("ship", "move", "5:1", "--forward", "1", "--ticks", "0")]
    [InlineData("ship", "move", "5:1", "--forward", "1", "--ticks", "1.5")]
    [InlineData("ship", "move", "5:1", "--forward", "1", "--ticks", "3601")]
    public void Bad_moves_are_usage_errors(params string[] argv) =>
        Assert.Throws<FormatException>(() => ShipArgs.Move(Line(argv)));

    [Fact]
    public void Rotate_only_turns()
    {
        var p = ShipArgs.Rotate(Line("ship", "rotate", "5:1", "--pitch", "0.5"));
        Assert.Null(p.Move);
        Assert.Equal(new TurnRate(0.5, 0, 0), p.Rotate);
        Assert.Throws<FormatException>(() => ShipArgs.Rotate(Line("ship", "rotate", "5:1")));
        Assert.Throws<FormatException>(() => Line("ship", "rotate", "5:1", "--forward", "1"));
    }

    [Fact]
    public void Dampeners_read_or_switch()
    {
        Assert.Equal(new ShipDampenersParams { Grid = "id:5:1" }, ShipArgs.Dampeners(Line("ship", "dampeners", "5:1")));
        Assert.Equal(new ShipDampenersParams { Grid = "name:Blue Ship", On = true }, ShipArgs.Dampeners(Line("ship", "dampeners", "Blue", "Ship", "ON")));
        Assert.False(ShipArgs.Dampeners(Line("ship", "dampeners", "5:1", "off")).On);
        Assert.Throws<FormatException>(() => ShipArgs.Dampeners(Line("ship", "dampeners")));
    }

    [Fact]
    public void State_and_stop_need_a_grid()
    {
        var state = Line("ship", "Blue", "Ship");
        Assert.Equal("ship", state.CommandResult.Command.Name);
        Assert.Equal("name:Blue Ship", ShipArgs.Grid(state));
        Assert.Equal("id:5:1", ShipArgs.Grid(Line("ship", "stop", "5:1")));
        Assert.Throws<FormatException>(() => ShipArgs.Grid(Line("ship")));
    }

    [Fact]
    public void Player_sits_in_a_block()
    {
        var args = Line("player", "sit", "Blue", "Ship", "--name", "Cockpit");
        Assert.Equal("sit", args.CommandResult.Command.Name);
        Assert.Equal(new BlockRef { Grid = "name:Blue Ship", Name = "Cockpit" }, BlockArgs.Get(args));
        Assert.Equal("id:7:1", BlockArgs.Get(Line("player", "sit", "7:1")).Block);
        Assert.Throws<FormatException>(() => BlockArgs.Get(Line("player", "sit")));

        Assert.Equal("stand", Line("player", "stand").CommandResult.Command.Name);
        Assert.Equal("player", Line("player").CommandResult.Command.Name);
    }
}
