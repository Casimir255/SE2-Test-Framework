using System.Text.Json;
using SE2.TestFramework.Agent;
using SE2.TestFramework.Cli;
using SE2.TestFramework.Client;
using SE2.TestFramework.Protocol;
using Xunit;

namespace SE2.TestFramework.Protocol.Tests;

public class GridAxesTests
{
    [Theory]
    [InlineData("forward", "forward")]
    [InlineData(" LEFT ", "left")]
    [InlineData("-z", "forward")]
    [InlineData("+Z", "backward")]
    [InlineData("x", "right")]
    [InlineData("-y", "down")]
    public void Parse_NamesAndSignedAxes(string text, string expected) => Assert.Equal(expected, GridAxes.Parse(text));

    [Theory]
    [InlineData("")]
    [InlineData("north")]
    [InlineData("--z")]
    public void Parse_RefusesOthers(string text) => Assert.Throws<FormatException>(() => GridAxes.Parse(text));

    [Theory]
    [InlineData(null, null, "forward", "up")]
    [InlineData("left", null, "left", "up")]
    [InlineData(null, "right", "forward", "right")]
    [InlineData("up", null, "up", "backward")]
    [InlineData("down", null, "down", "forward")]
    [InlineData(null, "forward", "down", "forward")]
    [InlineData(null, "backward", "up", "backward")]
    [InlineData("-x", "+z", "left", "backward")]
    public void Orientation_FillsInWhatIsMissing(string? forward, string? up, string expectedForward, string expectedUp) =>
        Assert.Equal((expectedForward, expectedUp), GridAxes.Orientation(forward, up));

    [Fact]
    public void Orientation_EveryPairIsAtRightAnglesOrRefused()
    {
        string[] all = [GridAxes.Forward, GridAxes.Backward, GridAxes.Left, GridAxes.Right, GridAxes.Up, GridAxes.Down];
        int valid = 0;
        foreach (string f in all)
        {
            Assert.Equal(f, GridAxes.Opposite(GridAxes.Opposite(f)));
            foreach (string u in all)
            {
                if (f == u || f == GridAxes.Opposite(u))
                    Assert.Throws<FormatException>(() => GridAxes.Orientation(f, u));
                else if (GridAxes.Orientation(f, u) == (f, u))
                    valid++;
            }
        }
        Assert.Equal(24, valid);
    }
}

public class BuildingMessageTests
{
    private static T RoundTrip<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Json.Options), Json.Options)!;

    private static readonly BlockPlaceParams Place = new() { Grid = "7:1", Type = "Armor", Cell = [0, -1, 2] };

    [Fact]
    public void Place_RoundTrips()
    {
        var back = RoundTrip(Place with { Forward = "left", Up = "down", SkipChecks = true });
        Assert.Equal([0, -1, 2], back.Cell!);
        Assert.Equal(("7:1", "Armor", "left", "down", true), (back.Grid, back.Type, back.Forward, back.Up, back.SkipChecks));
        Assert.False(RoundTrip(Place).SkipChecks);
        Assert.Null(back.Validate());
    }

    [Fact]
    public void Place_Validates()
    {
        Assert.Null(Place.Validate());
        Assert.NotNull((Place with { Grid = " " }).Validate());
        Assert.NotNull((Place with { Type = "" }).Validate());
        Assert.NotNull((Place with { Cell = null }).Validate());
        Assert.NotNull((Place with { Cell = [1, 2] }).Validate());
        Assert.NotNull((Place with { Cell = [0, int.MinValue, 0] }).Validate());
        Assert.NotNull((Place with { Forward = "north" }).Validate());
        Assert.Contains("right angles", (Place with { Forward = "up", Up = "down" }).Validate());
    }

    [Theory]
    [InlineData(null, null, false)]
    [InlineData(5.0, 0.5, false)]
    [InlineData(5.0, null, true)]
    [InlineData(0.0, null, false)]
    [InlineData(-1.0, null, false)]
    [InlineData(double.NaN, null, false)]
    [InlineData(double.PositiveInfinity, null, false)]
    [InlineData(null, 1.0, true)]
    [InlineData(null, 1.1, false)]
    [InlineData(null, double.NaN, false)]
    public void Damage_Validates(double? amount, double? fraction, bool valid) =>
        Assert.Equal(valid, new BlockDamageParams { Block = "7:1", Amount = amount, Fraction = fraction }.ValidateDamage() == null);

    [Theory]
    [InlineData(null, true)]
    [InlineData(1.0, true)]
    [InlineData(0.0, false)]
    [InlineData(-0.5, false)]
    [InlineData(double.NaN, false)]
    public void Repair_Validates(double? ratio, bool valid) =>
        Assert.Equal(valid, new BlockRepairParams { Block = "7:1", Ratio = ratio }.ValidateRepair() == null);

    [Fact]
    public void DamageAndRepair_NeedABlock()
    {
        Assert.NotNull(new BlockDamageParams { Amount = 1 }.ValidateDamage());
        Assert.NotNull(new BlockRepairParams().ValidateRepair());
    }

    [Theory]
    [InlineData(0, 0, 0, true)]
    [InlineData(GridVelocityParams.MaxLinear, 0, 0, true)]
    [InlineData(GridVelocityParams.MaxLinear, GridVelocityParams.MaxLinear, 0, false)]
    [InlineData(double.NaN, 0, 0, false)]
    [InlineData(0, double.NegativeInfinity, 0, false)]
    public void Velocity_Validates(double x, double y, double z, bool valid) =>
        Assert.Equal(valid, new GridVelocityParams { Grid = "7:1", Linear = new Vec3(x, y, z) }.Validate() == null);

    [Fact]
    public void Velocity_ChecksAngularAndGrid()
    {
        Assert.NotNull(new GridVelocityParams { Grid = "7:1", Angular = new Vec3(0, GridVelocityParams.MaxAngular + 1, 0) }.Validate());
        Assert.NotNull(new GridVelocityParams().Validate());
        Assert.Null(new GridVelocityParams { Grid = "7:1" }.Validate());
        Assert.NotNull(new GridStaticParams().Validate());
    }

    [Fact]
    public void Results_RoundTrip()
    {
        var back = RoundTrip(new BlockDamageResult
        {
            Destroyed = true,
            HealthBefore = 1,
            HealthAfter = 0.2,
            Grid = new GridAftermath { GridId = "7:1", Gone = true, SplitOff = { new GridPiece { Id = "8:1", Blocks = 3 } } },
        });
        Assert.True(back.Destroyed && back.Grid!.Gone);
        Assert.Equal(new GridPiece { Id = "8:1", Blocks = 3 }, Assert.Single(back.Grid!.SplitOff));
    }

    [Fact]
    public async Task Client_RefusesBadRequestsBeforeSending()
    {
        using var client = new Se2Client(new EndpointInfo());
        await Assert.ThrowsAsync<ArgumentException>(() => client.PlaceBlockAsync(new BlockPlaceParams()));
        await Assert.ThrowsAsync<ArgumentException>(() => client.DamageBlockAsync(new BlockDamageParams { Block = "7:1", Amount = double.NaN }));
        await Assert.ThrowsAsync<ArgumentException>(() => client.RepairBlockAsync(new BlockRepairParams { Block = "7:1", Ratio = 2 }));
        await Assert.ThrowsAsync<ArgumentException>(() => client.RemoveBlockAsync(new BlockRef()));
        await Assert.ThrowsAsync<ArgumentException>(() => client.GridVelocityAsync("7:1", new Vec3(double.NaN, 0, 0)));
    }
}

public class BlockTypeNamesTests
{
    private static readonly ItemType[] Types =
    [
        new() { Id = "11111111-1111-1111-1111-111111111111", Name = "ArmorBlock_250", DisplayName = "Armor Block" },
        new() { Id = "22222222-2222-2222-2222-222222222222", Name = "ArmorBlock_50", DisplayName = "Armor Block" },
    ];

    private static string Problem(string wanted) =>
        Assert.Throws<FormatException>(() => ItemNames.Resolve(Types, wanted, "block type", Methods.BlocksTypes)).Message;

    [Fact]
    public void Resolve_SaysBlockType()
    {
        Assert.Equal("ArmorBlock_50", ItemNames.Resolve(Types, "armorblock_50", "block type", Methods.BlocksTypes).Name);
        Assert.Contains("2 block types are called", Problem("Armor Block"));
        Assert.Contains(Types[1].Id, Problem("Armor Block"));
        Assert.Contains("No block type is called", Problem("ArmorBlock"));
        Assert.Contains(Methods.BlocksTypes, Problem("zzz"));
        Assert.Contains("No block type has the id", Problem(Guid.NewGuid().ToString()));
    }
}

public class BuildArgsTests
{
    private static System.CommandLine.ParseResult Parse(params string[] argv) => CommandLine.Parse(argv);

    [Fact]
    public void Types_JoinsTheName()
    {
        var p = BuildArgs.Types(Parse("block", "types", "armor", "block", "--limit", "5"));
        Assert.Equal(("armor block", 5), (p.NameContains, p.Limit));
        Assert.Null(BuildArgs.Types(Parse("block", "types")).NameContains);
        Assert.Throws<FormatException>(() => BuildArgs.Types(Parse("block", "types", "--limit", "0")));
    }

    [Fact]
    public void Place_ReadsEverything()
    {
        var p = BuildArgs.Place(Parse("block", "place", "name:Blue", "Ship", "--type", "Armor Block", "--cell", "0", "-1", "2", "--forward", "-x", "--up", "down", "--skip-checks"));
        Assert.Equal("name:Blue Ship", p.Grid);
        Assert.Equal("Armor Block", p.Type);
        Assert.Equal([0, -1, 2], p.Cell!);
        Assert.Equal(("left", "down"), GridAxes.Orientation(p.Forward, p.Up));
        Assert.True(p.SkipChecks);
        Assert.False(BuildArgs.Place(Parse("block", "place", "7:1", "--type", "A", "--cell=1,2,3")).SkipChecks);
    }

    [Theory]
    [InlineData("--type", "A", "--cell", "0,0,0")]
    [InlineData("7:1", "--cell", "0,0,0")]
    [InlineData("7:1", "--type", "A")]
    [InlineData("7:1", "--type", "A", "--cell", "0,0,0", "--forward", "north")]
    [InlineData("7:1", "--type", "A", "--cell", "0,0,0", "--forward", "up")] // fine alone, not with --up up
    public void Place_RefusesIncompleteOrWrong(params string[] argv)
    {
        string[] full = argv.Contains("up") ? [.. argv, "--up", "up"] : argv;
        Assert.Throws<FormatException>(() => BuildArgs.Place(Parse(["block", "place", .. full])));
    }

    [Fact]
    public void Damage_AmountOrFraction()
    {
        var p = BuildArgs.Damage(Parse("block", "damage", "7:1", "--cell", "1,2,3", "--fraction", "0.5"));
        Assert.Equal(("id:7:1", 0.5, null), (p.Grid, p.Fraction, p.Amount));
        Assert.Equal(100, BuildArgs.Damage(Parse("block", "damage", "7:1", "--amount", "100")).Amount);
        Assert.Throws<FormatException>(() => BuildArgs.Damage(Parse("block", "damage", "7:1")));
        Assert.Throws<FormatException>(() => BuildArgs.Damage(Parse("block", "damage", "7:1", "--amount", "1", "--fraction", "1")));
        Assert.Throws<FormatException>(() => BuildArgs.Damage(Parse("block", "damage", "7:1", "--amount", "-1")));
    }

    [Fact]
    public void Repair_RatioIsOptional()
    {
        Assert.Null(BuildArgs.Repair(Parse("block", "repair", "7:1")).Ratio);
        Assert.Equal(0.25, BuildArgs.Repair(Parse("block", "repair", "7:1", "--ratio", "0.25")).Ratio);
        Assert.Throws<FormatException>(() => BuildArgs.Repair(Parse("block", "repair", "7:1", "--ratio", "2")));
    }

    [Fact]
    public void Velocity_ReadsOrSets()
    {
        var read = BuildArgs.Velocity(Parse("velocity", "name:Blue", "Ship"));
        Assert.Equal(("name:Blue Ship", null, null), (read.Grid, read.Linear, read.Angular));
        var set = BuildArgs.Velocity(Parse("velocity", "7:1", "--linear", "1", "-2.5", "0", "--angular", "0,0.5,0"));
        Assert.Equal((new Vec3(1, -2.5, 0), new Vec3(0, 0.5, 0)), (set.Linear, set.Angular));
        Assert.Throws<FormatException>(() => BuildArgs.Velocity(Parse("velocity", "7:1", "--linear", "99999,0,0")));
        Assert.Throws<FormatException>(() => BuildArgs.Velocity(Parse("velocity")));
    }

    [Fact]
    public void Static_OnOffOrRead()
    {
        Assert.True(BuildArgs.Static(Parse("static", "name:Blue", "Ship", "on")).Static);
        Assert.False(BuildArgs.Static(Parse("static", "7:1", "OFF")).Static);
        var read = BuildArgs.Static(Parse("static", "7:1"));
        Assert.Equal(("id:7:1", null), (read.Grid, read.Static));
        Assert.Throws<FormatException>(() => BuildArgs.Static(Parse("static")));
    }

    [Theory]
    [InlineData("block 7:1", "block")]
    [InlineData("block 7:1 --cell 0,0,0", "block")]
    [InlineData("block set 7:1 --on", "set")]
    [InlineData("block remove 7:1 --name Lamp", "remove")]
    public void OtherBlockCommandsStillParse(string line, string command)
    {
        var args = Parse(line.Split(' '));
        Assert.Equal(command, args.CommandResult.Command.Name);
        Assert.Null(BlockArgs.Get(args).Validate());
    }
}
