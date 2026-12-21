using System.CommandLine;
using System.Text.Json;
using SE2.TestFramework.Agent;
using SE2.TestFramework.Cli;
using SE2.TestFramework.Protocol;
using Xunit;

namespace SE2.TestFramework.Protocol.Tests;

// ---------------------------------------------------------------- wire types

public class BlockMessageTests
{
    private static T RoundTrip<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Json.Options), Json.Options)!;

    [Fact]
    public void Block_without_switch_or_name_leaves_them_out()
    {
        var armor = new BlockInfo { Id = "7:1", TypeName = "Armor", TypeId = "ArmorBlock", Cell = [1, -2, 3], Health = 0.5, MaxHealth = 100, BuildProgress = 1 };
        var json = JsonSerializer.SerializeToElement(armor, Json.Options);
        Assert.False(json.TryGetProperty("enabled", out _));
        Assert.False(json.TryGetProperty("customName", out _));
        Assert.Equal("[1,-2,3]", json.GetProperty("cell").GetRawText());

        var back = RoundTrip(armor);
        Assert.Null(back.Enabled);
        Assert.Null(back.Working);
        Assert.Equal(0.5, back.Health);
    }

    [Fact]
    public void Block_details_keep_block_fields_and_settings()
    {
        var details = new BlockDetails
        {
            Id = "7:1",
            Enabled = false,
            GridId = "5:1",
            Settings =
            [
                new() { Name = "ResourceContainerComponent.Mode", Type = "ContainerMode", Value = "Auto", Writable = true, Allowed = ["Auto", "Charge"] },
                new() { Name = "ThrusterComponent.ThrustOverride", Type = "float", Value = 0.1f, Writable = true },
                new() { Name = "FunctionalBlockComponent.Working", Type = "bool", Value = true },
            ],
        };
        var back = RoundTrip(details);
        Assert.Equal("7:1", back.Id);
        Assert.False(back.Enabled);
        Assert.Equal("5:1", back.GridId);
        Assert.Equal(["Auto", "0.1", "True"], back.Settings.Select(s => s.Value!.ToString()));
        Assert.Equal(["Auto", "Charge"], back.Settings[0].Allowed);
        Assert.False(back.Settings[2].Writable);
    }

    [Fact]
    public void Set_params_carry_the_block_and_plain_values()
    {
        var back = RoundTrip(new BlockSetParams
        {
            Grid = "name:Ship",
            Cell = [0, 1, 2],
            Enabled = true,
            Settings = new() { ["A.B"] = 5, ["A.C"] = "x", ["A.D"] = null },
        });
        Assert.Equal([0, 1, 2], back.Cell!);
        Assert.True(back.Enabled);
        Assert.Equal(5, SettingValues.Convert((JsonElement?)back.Settings!["A.B"], typeof(int)));
        Assert.Equal("x", SettingValues.Convert((JsonElement?)back.Settings["A.C"], typeof(string)));
        Assert.Null(back.Settings["A.D"]);
    }

    [Fact]
    public void Power_result_round_trips()
    {
        var back = RoundTrip(new GridPowerResult
        {
            GridId = "5:1",
            On = true,
            Resources = [new() { Resource = "Electricity", Available = 10, Consumed = 2.5 }],
            Storage = [new() { BlockId = "7:1", Level = 0.25, Flow = -3, Mode = "Discharge" }],
        });
        Assert.True(back.On);
        Assert.Equal(2.5, Assert.Single(back.Resources).Consumed);
        Assert.Equal(-3, Assert.Single(back.Storage).Flow);
    }

    [Fact]
    public void Block_ref_needs_exactly_one_way_to_name_a_block()
    {
        Assert.Null(new BlockRef { Block = "45:1" }.Validate());
        Assert.Null(new BlockRef { Block = "id:45:1" }.Validate());
        Assert.Null(new BlockRef { Grid = "name:Ship", Cell = [1, 2, 3] }.Validate());
        Assert.Null(new BlockRef { Grid = "name:Ship", Name = "Battery" }.Validate());

        Assert.NotNull(new BlockRef().Validate());
        Assert.NotNull(new BlockRef { Block = "name:Battery" }.Validate());
        Assert.NotNull(new BlockRef { Block = "45:1", Grid = "name:Ship" }.Validate());
        Assert.NotNull(new BlockRef { Grid = "name:Ship" }.Validate());
        Assert.NotNull(new BlockRef { Grid = "name:Ship", Cell = [1, 2, 3], Name = "Battery" }.Validate());
        Assert.NotNull(new BlockRef { Grid = "name:Ship", Cell = [1, 2] }.Validate());
        Assert.NotNull(new BlockRef { Name = "Battery" }.Validate());
    }

    [Fact]
    public void Set_params_need_a_change()
    {
        Assert.Null(new BlockSetParams { Block = "45:1", Enabled = false }.ValidateChange());
        Assert.NotNull(new BlockSetParams { Block = "45:1" }.ValidateChange());
        Assert.NotNull(new BlockSetParams { Block = "45:1", Settings = new() }.ValidateChange());
        Assert.NotNull(new BlockSetParams { Block = "45:1", CustomName = " " }.ValidateChange());
        Assert.NotNull(new BlockSetParams { Enabled = true }.ValidateChange());
    }

    [Theory]
    [InlineData("1,2")]
    [InlineData("1,2,3.5")]
    [InlineData("a,b,c")]
    public void Bad_cells_are_refused(string text) => Assert.Throws<FormatException>(() => BlockRef.ParseCell(text));
}

// ---------------------------------------------------------------- value conversion

public class SettingValuesTests
{
    private enum Mode { Auto, Charge, Discharge }

    [Flags]
    private enum Sides { None = 0, Left = 1, Right = 2 }

    private class BaseComponent
    {
        public bool Enabled { get; set; }
        public float Health { get; private set; } = 1;
        public int Computed => 5;
        public object? Complex { get; set; }
        public static int Shared { get; set; }
        protected int Hidden { get; set; }
    }

    private sealed class DerivedComponent : BaseComponent
    {
        public Mode Mode { get; set; }
        public int Fixed { get; init; }
        public int this[int i] { get => i; set { } }
    }

    private static object? Convert(object? value, Type type) =>
        SettingValues.Convert(value == null ? null : JsonSerializer.SerializeToElement(value), type);

    [Theory]
    [InlineData(true, typeof(bool), true)]
    [InlineData("False", typeof(bool), false)]
    [InlineData("on", typeof(bool), true)]
    [InlineData(5, typeof(int), 5)]
    [InlineData("-5", typeof(int), -5)]
    [InlineData("5.0", typeof(int), 5)]
    [InlineData("1e3", typeof(int), 1000)]
    [InlineData(255, typeof(byte), (byte)255)]
    [InlineData(0.5, typeof(float), 0.5f)]
    [InlineData("0.25", typeof(double), 0.25)]
    [InlineData("discharge", typeof(Mode), Mode.Discharge)]
    [InlineData("left, Right", typeof(Sides), Sides.Left | Sides.Right)]
    [InlineData(" kept ", typeof(string), " kept ")]
    [InlineData(7, typeof(string), "7")]
    [InlineData("null", typeof(bool?), null)]
    [InlineData(null, typeof(int?), null)]
    [InlineData("3", typeof(int?), 3)]
    public void Valid_values_convert(object? value, Type type, object? expected) => Assert.Equal(expected, Convert(value, type));

    [Theory]
    [InlineData("maybe", typeof(bool), "true or false")]
    [InlineData(1, typeof(bool), "true or false")]
    [InlineData("1.5", typeof(int), "whole number")]
    [InlineData(300, typeof(byte), "0..255")]
    [InlineData("1,5", typeof(float), "a number")]
    [InlineData("1e60", typeof(float), "a number")]
    [InlineData("NaN", typeof(double), "a number")]
    [InlineData("Off", typeof(Mode), "Auto, Charge, Discharge")]
    [InlineData("1", typeof(Mode), "Auto, Charge, Discharge")]
    [InlineData("Auto,Charge", typeof(Mode), "Auto, Charge, Discharge")]
    [InlineData(null, typeof(string), "not null")]
    [InlineData(null, typeof(int), "not null")]
    [InlineData(new[] { 1, 2 }, typeof(int), "not a JSON array")]
    public void Invalid_values_say_what_is_allowed(object? value, Type type, string expected) =>
        Assert.Contains(expected, Assert.Throws<FormatException>(() => Convert(value, type)).Message);

    [Fact]
    public void Fixed_point_stays_in_the_games_range()
    {
        Assert.Equal(1.5m, SettingValues.ConvertFixedPoint(JsonSerializer.SerializeToElement("1.5")));
        Assert.Throws<FormatException>(() => SettingValues.ConvertFixedPoint(JsonSerializer.SerializeToElement("1e13")));
        // The same arithmetic as the game's conversion must fit a long.
        Assert.True(SettingValues.FixedPointLimit * 1_000_000m + 0.5m <= long.MaxValue);
    }

    [Fact]
    public void Wire_values_are_plain_json()
    {
        Assert.Equal("Charge", SettingValues.ToWire(Mode.Charge));
        Assert.Equal("NaN", SettingValues.ToWire(float.NaN));
        Assert.Equal(2f, SettingValues.ToWire(2f));
        Assert.Null(SettingValues.ToWire(null));
    }

    [Fact]
    public void Settings_are_simple_properties_with_a_setter()
    {
        var found = SettingValues.Settable(typeof(DerivedComponent), SettingValues.IsSimple);
        Assert.Equal(["Enabled", "Fixed", "Health", "Mode"], found.Select(p => p.Name).Order());
        Assert.Equal(["Enabled", "Mode"], found.Where(SettingValues.IsWritable).Select(p => p.Name).Order());
    }

    [Fact]
    public void Names_resolve_in_full_or_when_unique()
    {
        string[] names = ["Pump.Enabled", "Power.Enabled", "Battery.Mode"];
        Assert.Equal("Pump.Enabled", SettingValues.ResolveName(names, "pump.enabled"));
        Assert.Equal("Battery.Mode", SettingValues.ResolveName(names, "mode"));
        Assert.Contains("Pump.Enabled, Power.Enabled", Assert.Throws<FormatException>(() => SettingValues.ResolveName(names, "Enabled")).Message);
        Assert.Contains("Battery.Mode", Assert.Throws<FormatException>(() => SettingValues.ResolveName(names, "Nope")).Message);
    }

    [Fact]
    public void Type_names_are_readable()
    {
        Assert.Equal("bool?", SettingValues.TypeName(typeof(bool?)));
        Assert.Equal("Mode", SettingValues.TypeName(typeof(Mode)));
        Assert.Equal(["Auto", "Charge", "Discharge"], SettingValues.AllowedNames(typeof(Mode?))!);
        Assert.Null(SettingValues.AllowedNames(typeof(int)));
    }
}

// ---------------------------------------------------------------- CLI arguments

public class BlockArgsTests
{
    private static ParseResult Line(params string[] argv) => CommandLine.Parse(argv);

    [Fact]
    public void Blocks_takes_filters()
    {
        var p = BlockArgs.List(Line("blocks", "Blue", "Ship", "--type", "battery", "--name", "main", "--limit", "5"));
        Assert.Equal(new BlocksListParams { Grid = "name:Blue Ship", TypeContains = "battery", NameContains = "main", Limit = 5 }, p);
        Assert.Throws<FormatException>(() => BlockArgs.List(Line("blocks")));
        Assert.Throws<FormatException>(() => BlockArgs.List(Line("blocks", "5:1", "--limit", "0")));
    }

    [Fact]
    public void Block_by_id_cell_or_name()
    {
        Assert.Equal("id:45:1", BlockArgs.Get(Line("block", "45:1")).Block);

        // PowerShell splits an unquoted 1,-2,3 into three arguments.
        foreach (var args in new[] { Line("block", "name:Ship", "--cell", "1,-2,3"), Line("block", "name:Ship", "--cell", "1", "-2", "3") })
        {
            var r = BlockArgs.Get(args);
            Assert.Equal("name:Ship", r.Grid);
            Assert.Equal([1, -2, 3], r.Cell!);
        }

        Assert.Equal("Main Battery", BlockArgs.Get(Line("block", "5:1", "--name", "Main Battery")).Name);
    }

    [Fact]
    public void Block_usage_errors()
    {
        Assert.Contains("--cell", Assert.Throws<FormatException>(() => BlockArgs.Get(Line("block", "name:Ship"))).Message);
        Assert.Throws<FormatException>(() => BlockArgs.Get(Line("block")));
        Assert.Throws<FormatException>(() => BlockArgs.Get(Line("block", "5:1", "--cell", "1,2,3", "--name", "x")));
    }

    [Fact]
    public void Block_set_collects_every_change()
    {
        var args = Line("block", "set", "45:1", "--off", "--rename", "Spare", "--set", "A.Mode=Charge", "--set", "A.Text=a=b");
        Assert.Equal("set", args.CommandResult.Command.Name);
        var p = BlockArgs.Set(args);
        Assert.Equal("id:45:1", p.Block);
        Assert.False(p.Enabled);
        Assert.Equal("Spare", p.CustomName);
        Assert.Equal("Charge", p.Settings!["A.Mode"]);
        Assert.Equal("a=b", p.Settings["A.Text"]);

        Assert.True(BlockArgs.Set(Line("block", "set", "--on", "Blue", "Ship", "--name", "Lamp")).Enabled);
    }

    [Fact]
    public void Block_set_usage_errors()
    {
        Assert.Contains("--set", Assert.Throws<FormatException>(() => BlockArgs.Set(Line("block", "set", "45:1"))).Message);
        Assert.Throws<FormatException>(() => BlockArgs.Set(Line("block", "set", "45:1", "--on", "--off")));
        Assert.Throws<FormatException>(() => BlockArgs.Set(Line("block", "set", "45:1", "--set", "Mode")));
        Assert.Throws<FormatException>(() => BlockArgs.Set(Line("block", "set", "45:1", "--set", "A=1", "--set", "A=2")));
        Assert.Throws<FormatException>(() => BlockArgs.Set(Line("block", "set", "--on")));
    }

    [Fact]
    public void Power_reads_or_switches()
    {
        Assert.Equal(new GridPowerParams { Grid = "name:Blue Ship" }, BlockArgs.Power(Line("power", "Blue", "Ship")));
        Assert.Equal(new GridPowerParams { Grid = "name:Blue Ship", On = false }, BlockArgs.Power(Line("power", "Blue", "Ship", "off")));
        Assert.Equal(new GridPowerParams { Grid = "id:5:1", On = true }, BlockArgs.Power(Line("power", "5:1", "ON")));
        Assert.Throws<FormatException>(() => BlockArgs.Power(Line("power")));
    }
}
