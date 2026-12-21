using System.CommandLine;
using System.Text.Json;
using SE2.TestFramework.Cli;
using SE2.TestFramework.Client;
using SE2.TestFramework.Protocol;
using Xunit;

namespace SE2.TestFramework.Protocol.Tests;

// ---------------------------------------------------------------- wire types

public class EnvironmentMessageTests
{
    private static readonly Vec3 NotANumber = new(0, double.NaN, 0);

    [Fact]
    public void Ray_hit_round_trips_and_leaves_out_what_is_not_there()
    {
        var hit = new EnvRaycastResult
        {
            Hit = true,
            To = new(0, -10, 0),
            Position = new(0, -4, 0),
            Normal = new(0, 1, 0),
            Distance = 4,
            EntityId = "7:1",
            Kind = "CubeGrid",
            Name = "Blue Ship",
            Block = new() { Id = "8:1", TypeName = "Armor", TypeId = "ArmorBlock", Cell = [1, -2, 3] },
        };
        string text = JsonSerializer.Serialize(hit, Json.Options);
        var back = JsonSerializer.Deserialize<EnvRaycastResult>(text, Json.Options)!;
        Assert.Equal(new[] { 1, -2, 3 }, back.Block!.Cell);
        Assert.Equal(text, JsonSerializer.Serialize(back, Json.Options));

        var miss = JsonSerializer.SerializeToElement(new EnvRaycastResult(), Json.Options);
        Assert.False(miss.GetProperty("hit").GetBoolean());
        foreach (string name in new[] { "position", "normal", "distance", "entityId", "block", "material", "note" })
            Assert.False(miss.TryGetProperty(name, out _), name);
    }

    [Fact]
    public void Terrain_that_is_not_loaded_has_no_altitude()
    {
        var json = JsonSerializer.SerializeToElement(new EnvSurfaceResult { ZeroLevelAltitude = 5000 }, Json.Options);
        Assert.False(json.GetProperty("loaded").GetBoolean());
        Assert.Equal(5000, json.GetProperty("zeroLevelAltitude").GetDouble());
        Assert.False(json.TryGetProperty("altitude", out _));
        Assert.False(json.TryGetProperty("surface", out _));
    }

    [Fact]
    public void Place_is_a_point_or_an_entity()
    {
        Assert.Null(new EnvPlaceParams().Validate());
        Assert.Null(new EnvPlaceParams { Point = new(1, 2, 3) }.Validate());
        Assert.Null(new EnvPlaceParams { Entity = "7:1" }.Validate());
        Assert.NotNull(new EnvPlaceParams { Point = new(1, 2, 3), Entity = "7:1" }.Validate());
        Assert.NotNull(new EnvPlaceParams { Point = NotANumber }.Validate());
    }

    [Fact]
    public void Ray_needs_one_start_and_one_target()
    {
        var down = new EnvRaycastParams { Direction = new(0, -1, 0) };
        Assert.Null(down.Validate());
        Assert.Null(new EnvRaycastParams { ToPoint = Vec3.Zero }.Validate());
        Assert.Null(new EnvRaycastParams { ToEntity = "7:1", Length = 50 }.Validate());

        Assert.NotNull(new EnvRaycastParams().Validate());
        Assert.NotNull((down with { ToPoint = Vec3.Zero }).Validate());
        Assert.NotNull((down with { ToEntity = "7:1" }).Validate());
        Assert.NotNull((down with { FromPoint = Vec3.Zero, FromEntity = "7:1" }).Validate());
        Assert.NotNull((down with { FromPoint = NotANumber }).Validate());
        Assert.NotNull((down with { Direction = Vec3.Zero }).Validate());
        Assert.NotNull((down with { Direction = NotANumber }).Validate());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(EnvRaycastParams.MaxLength + 1)]
    [InlineData(double.NaN)]
    public void Ray_length_is_limited(double bad)
    {
        Assert.NotNull(new EnvRaycastParams { Direction = new(1, 0, 0), Length = bad }.Validate());
        Assert.Null(new EnvRaycastParams { Direction = new(1, 0, 0), Length = EnvRaycastParams.MaxLength }.Validate());
    }

    [Fact]
    public void Ray_ignores_a_limited_number_of_entities()
    {
        var ray = new EnvRaycastParams { ToPoint = Vec3.Zero };
        Assert.Null((ray with { Ignore = Enumerable.Repeat("7:1", EnvRaycastParams.MaxIgnored).ToList() }).Validate());
        Assert.NotNull((ray with { Ignore = Enumerable.Repeat("7:1", EnvRaycastParams.MaxIgnored + 1).ToList() }).Validate());
    }

    [Fact]
    public async Task Client_refuses_bad_requests_before_sending()
    {
        using var client = new Se2Client(new EndpointInfo());
        await Assert.ThrowsAsync<ArgumentException>(() => client.RaycastAsync(new EnvRaycastParams()));
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetGravityAsync(new EnvPlaceParams { Point = NotANumber }));
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetSurfaceAsync(new EnvPlaceParams { Point = Vec3.Zero, Entity = "7:1" }));
    }
}

// ---------------------------------------------------------------- maths

public class EnvironmentMathTests
{
    private static void Near(Vec3 expected, Vec3? actual) => Assert.True(actual != null && expected.DistanceTo(actual) < 1e-6, $"{actual} is not {expected}");

    [Theory]
    [InlineData(1)]
    [InlineData(1e-200)]
    [InlineData(1e200)]
    public void Normalize_works_at_any_scale(double scale) =>
        Near(new(0.6, 0, -0.8), EnvironmentMath.Normalize(new(3 * scale, 0, -4 * scale)));

    [Fact]
    public void Normalize_needs_a_direction()
    {
        Assert.Null(EnvironmentMath.Normalize(Vec3.Zero));
        Assert.Null(EnvironmentMath.Normalize(new(double.NaN, 0, 0)));
        Assert.Null(EnvironmentMath.Normalize(new(double.PositiveInfinity, 0, 0)));
    }

    [Fact]
    public void Ray_ends_at_the_target_or_after_its_length()
    {
        Vec3 from = new(1, 1, 1), target = new(1, 11, 1);
        Assert.Equal(target, EnvironmentMath.RayEnd(from, target, null));
        Near(new(1, 4, 1), EnvironmentMath.RayEnd(from, target, 3));
        Near(new(1, 21, 1), EnvironmentMath.RayEnd(from, target, 20));
        Assert.Null(EnvironmentMath.RayEnd(from, from, 3));
    }

    [Fact]
    public void Distance_to_a_segment_stops_at_its_ends()
    {
        Vec3 from = new(0, 0, 0), to = new(10, 0, 0);
        Assert.Equal(3, EnvironmentMath.DistanceToSegment(new(5, 3, 0), from, to), 9);
        Assert.Equal(5, EnvironmentMath.DistanceToSegment(new(-3, 4, 0), from, to), 9);
        Assert.Equal(5, EnvironmentMath.DistanceToSegment(new(13, 0, 4), from, to), 9);
        Assert.Equal(5, EnvironmentMath.DistanceToSegment(new(3, 4, 0), from, from), 9);
    }

    [Fact]
    public void Gravity_reaches_a_sphere_or_a_box()
    {
        Vec3 corner = new(9, 9, -9);
        Assert.False(EnvironmentMath.InGravityRange(corner, 10, sphere: true));
        Assert.True(EnvironmentMath.InGravityRange(corner, 10, sphere: false));
        Assert.True(EnvironmentMath.InGravityRange(new(0, -10, 0), 10, sphere: true));
        Assert.False(EnvironmentMath.InGravityRange(new(0, 0, 10.1), 10, sphere: false));
    }

    [Fact]
    public void Nearest_planet_goes_by_its_surface()
    {
        var big = new PlanetInfo { Id = "1:1", Radius = 1000 };
        var moon = new PlanetInfo { Id = "2:1", Center = new(3000, 0, 0), Radius = 100 };
        // Closer to the moon's center, but closer to the big planet's surface.
        Assert.Equal(big, EnvironmentMath.Nearest([moon, big], new(1600, 0, 0)));
        Assert.Equal(moon, EnvironmentMath.Nearest([big, moon], new(2500, 0, 0)));
        Assert.Null(EnvironmentMath.Nearest([], Vec3.Zero));
    }
}

// ---------------------------------------------------------------- command line

public class EnvironmentArgsTests
{
    private static ParseResult Line(params string[] argv) => CommandLine.Parse(argv);

    [Theory]
    [InlineData("gravity")]
    [InlineData("surface")]
    public void Place_is_the_player_an_entity_or_a_point(string command)
    {
        Assert.Equal(command, Line("env", command).CommandResult.Command.Name);
        Assert.Equal(new EnvPlaceParams(), EnvironmentArgs.Place(Line("env", command)));
        Assert.Equal(new EnvPlaceParams { Entity = "name:Blue Ship" }, EnvironmentArgs.Place(Line("env", command, "Blue", "Ship")));
        Assert.Equal(new EnvPlaceParams { Point = new(1, -2, 3.5) }, EnvironmentArgs.Place(Line("env", command, "--at", "1,-2,3.5")));
        Assert.Equal(new EnvPlaceParams { Point = new(1, -2, 3.5) }, EnvironmentArgs.Place(Line("env", command, "--at", "1", "-2", "3.5")));
        Assert.Throws<FormatException>(() => EnvironmentArgs.Place(Line("env", command, "5:1", "--at", "1,2,3")));
        Assert.Throws<FormatException>(() => Line("env", command, "--at", "1,2"));
    }

    [Fact]
    public void Ray_takes_a_direction()
    {
        var p = EnvironmentArgs.Ray(Line("env", "ray", "--dir", "0", "-1", "0", "--length", "50"));
        Assert.Equal(new EnvRaycastParams { Direction = new(0, -1, 0), Length = 50 }, p);
    }

    [Fact]
    public void Ray_goes_from_a_place_to_a_target()
    {
        Assert.Equal(new EnvRaycastParams { FromEntity = "id:5:1", ToPoint = new(1, 2, 3) }, EnvironmentArgs.Ray(Line("env", "ray", "5:1", "--point", "1,2,3")));
        var p = EnvironmentArgs.Ray(Line("env", "ray", "--at", "1,2,3", "--to", "Blue Ship", "--ignore", "5:1", "--ignore", "Red Ship"));
        Assert.Equal(new Vec3(1, 2, 3), p.FromPoint);
        Assert.Null(p.FromEntity);
        Assert.Equal("name:Blue Ship", p.ToEntity);
        Assert.Equal(["id:5:1", "name:Red Ship"], p.Ignore);
    }

    [Theory]
    [InlineData("env", "ray")]
    [InlineData("env", "ray", "5:1")]
    [InlineData("env", "ray", "--dir", "0,0,0")]
    [InlineData("env", "ray", "--dir", "0,1,0", "--point", "1,2,3")]
    [InlineData("env", "ray", "--dir", "0,1,0", "--length", "20000")]
    [InlineData("env", "ray", "5:1", "--at", "1,2,3", "--dir", "0,1,0")]
    public void Bad_rays_are_usage_errors(params string[] argv) =>
        Assert.Throws<FormatException>(() => EnvironmentArgs.Ray(Line(argv)));

    [Fact]
    public void Air_is_only_known_at_an_entity()
    {
        Assert.Null(EnvironmentArgs.Entity(Line("env", "air")));
        Assert.Equal("id:5:1", EnvironmentArgs.Entity(Line("env", "air", "5:1")));
        Assert.Throws<FormatException>(() => Line("env", "air", "--at", "1,2,3"));
    }

    [Fact]
    public void Planets_take_nothing()
    {
        Assert.Equal("planets", Line("env", "planets").CommandResult.Command.Name);
        Assert.Throws<FormatException>(() => Line("env", "weather"));
    }
}
