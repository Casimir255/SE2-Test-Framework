using System.CommandLine;
using System.Text.Json;
using SE2.TestFramework.Agent;
using SE2.TestFramework.Cli;
using SE2.TestFramework.Client;
using SE2.TestFramework.Protocol;
using Xunit;

namespace SE2.TestFramework.Protocol.Tests;

// ---------------------------------------------------------------- wire types

public class InventoryMessageTests
{
    private static readonly InventoryTarget Player = new() { Entity = "player:local" };

    private static T RoundTrip<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Json.Options), Json.Options)!;

    [Fact]
    public void Move_params_round_trip()
    {
        var back = RoundTrip(new InventoryMoveParams
        {
            From = new() { Grid = "name:Ship", Cell = [1, -2, 3], Index = 1 },
            To = Player,
            Item = "Iron",
            Amount = 2.5,
            Conveyors = true,
        });
        Assert.Equal([1, -2, 3], back.From.Cell!);
        Assert.Equal(1, back.From.Index);
        Assert.Equal(Player, back.To);
        Assert.Equal(2.5, back.Amount);
        Assert.True(back.Conveyors);
        Assert.False(back.AllOrNothing);
        Assert.Null(back.Validate());
    }

    [Fact]
    public void Change_round_trips_and_leaves_out_the_missing_side()
    {
        var change = new InventoryChange
        {
            Items = [new() { Id = "a", Name = "Iron", Amount = 3 }],
            Amount = 3,
            Requested = 5,
            Note = "Full.",
            To = new() { TargetId = "7:1", Inventories = [new() { Index = 1, Role = "output", Mass = 3, MaxMass = 12, Fill = 0.25 }] },
        };
        Assert.False(JsonSerializer.SerializeToElement(change, Json.Options).TryGetProperty("from", out _));
        var back = RoundTrip(change);
        Assert.Equal(3, Assert.Single(back.Items).Amount);
        Assert.Equal(5, back.Requested);
        var inventory = Assert.Single(back.To!.Inventories);
        Assert.Equal("output", inventory.Role);
        Assert.Equal(0.25, inventory.Fill);
        Assert.Null(inventory.MaxStacks);
    }

    [Fact]
    public void Target_is_an_entity_or_a_block()
    {
        Assert.Null(Player.ValidateTarget());
        Assert.Null(new InventoryTarget { Entity = "45:1", Index = 0 }.ValidateTarget());
        Assert.Null(new InventoryTarget { Block = "45:1" }.ValidateTarget());
        Assert.Null(new InventoryTarget { Grid = "name:Ship", Name = "Cargo" }.ValidateTarget());

        Assert.NotNull(new InventoryTarget().ValidateTarget());
        Assert.NotNull(new InventoryTarget { Entity = "player:other" }.ValidateTarget());
        Assert.NotNull(new InventoryTarget { Entity = "45:1", Block = "45:1" }.ValidateTarget());
        Assert.NotNull(new InventoryTarget { Entity = "45:1", Cell = [1, 2, 3] }.ValidateTarget());
        Assert.NotNull(new InventoryTarget { Grid = "name:Ship" }.ValidateTarget());
        Assert.NotNull(new InventoryTarget { Entity = "45:1", Index = -1 }.ValidateTarget());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(0.0000001)]
    [InlineData(1e12)]
    public void Bad_amounts_are_refused_everywhere(double amount)
    {
        Assert.NotNull(new InventoryAddParams { Target = Player, Item = "Iron", Amount = amount }.Validate());
        Assert.NotNull(new InventoryRemoveParams { Target = Player, Item = "Iron", Amount = amount }.Validate());
        Assert.NotNull(new InventoryMoveParams { From = Player, To = new() { Entity = "7:1" }, Item = "Iron", Amount = amount }.Validate());
    }

    [Fact]
    public void Remove_takes_an_item_or_everything()
    {
        Assert.Null(new InventoryRemoveParams { Target = Player, Item = "Iron" }.Validate());
        Assert.Null(new InventoryRemoveParams { Target = Player, Everything = true }.Validate());
        Assert.NotNull(new InventoryRemoveParams { Target = Player }.Validate());
        Assert.NotNull(new InventoryRemoveParams { Target = Player, Item = "Iron", Everything = true }.Validate());
        Assert.NotNull(new InventoryRemoveParams { Target = Player, Amount = 1, Everything = true }.Validate());
    }

    [Fact]
    public void Missing_or_null_parts_are_problems_not_crashes()
    {
        Assert.NotNull(JsonSerializer.Deserialize<InventoryAddParams>("""{"target":null,"item":"x","amount":1}""", Json.Options)!.Validate());
        Assert.NotNull(JsonSerializer.Deserialize<InventoryRemoveParams>("""{"target":null}""", Json.Options)!.Validate());
        Assert.NotNull(JsonSerializer.Deserialize<InventoryMoveParams>("""{"from":null,"to":null}""", Json.Options)!.Validate());
        Assert.NotNull(new InventoryAddParams { Target = Player, Item = " ", Amount = 1 }.Validate());
    }

    [Fact]
    public async Task Client_refuses_bad_requests_before_sending()
    {
        using var client = new Se2Client(new EndpointInfo());
        await Assert.ThrowsAsync<ArgumentException>(() => client.AddItemsAsync(new() { Target = Player, Item = "Iron", Amount = double.NaN }));
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetInventoryAsync(new()));
    }
}

// ---------------------------------------------------------------- item names

public class ItemNamesTests
{
    private static ItemType Make(int n, string name, string display) =>
        new() { Id = new Guid(n, 0, 0, new byte[8]).ToString(), Name = name, DisplayName = display };

    private static readonly ItemType[] Items =
    [
        Make(1, "IronOre", "Iron Ore"),
        Make(2, "IronIngot", "Iron Ingot"),
        Make(3, "Rock_A", "Rock"),
        Make(4, "Rock_B", "Rock"),
        Make(5, "Same", "Copy one"),
        Make(6, "same", "Copy two"),
        Make(7, "Glass", "Window"),
        Make(8, "Window", "Frame"),
    ];

    private static string Problem(string wanted) => Assert.Throws<FormatException>(() => ItemNames.Resolve(Items, wanted)).Message;

    [Theory]
    [InlineData("IronOre", "IronOre")]
    [InlineData(" iron ORE ", "IronOre")]
    [InlineData("00000002-0000-0000-0000-000000000000", "IronIngot")]
    [InlineData("{00000002-0000-0000-0000-000000000000}", "IronIngot")]
    [InlineData("copy two", "same")]
    [InlineData("window", "Window")] // the stable name wins over another item's display name
    public void Whole_names_and_ids_resolve(string wanted, string expected) => Assert.Equal(expected, ItemNames.Resolve(Items, wanted).Name);

    [Fact]
    public void Ambiguous_names_list_the_ids()
    {
        Assert.Contains(Items[2].Id, Problem("rock"));
        Assert.Contains(Items[3].Id, Problem("rock"));
        Assert.Contains(Items[5].Id, Problem("SAME"));
    }

    [Fact]
    public void Unknown_names_suggest_but_never_guess()
    {
        string part = Problem("Iron");
        Assert.Contains("IronOre", part);
        Assert.Contains("IronIngot", part);
        Assert.Contains("Glass", Problem("Glas"));
        Assert.Contains("IronIngot", Problem("IronIgnot"));
        Assert.Contains(Methods.ItemsTypes, Problem("zzzzzzzzz"));
        Assert.Contains("No item has the id", Problem(Guid.Empty.ToString()));
    }

    [Fact]
    public void Filter_looks_at_both_names()
    {
        Assert.Equal(["Glass", "Window"], Items.Where(i => ItemNames.Matches(i, "WINDOW")).Select(i => i.Name));
        Assert.Equal(Items.Length, Items.Count(i => ItemNames.Matches(i, null)));
    }
}

// ---------------------------------------------------------------- CLI arguments

public class InventoryArgsTests
{
    private static ParseResult Line(params string[] argv) => CommandLine.Parse(argv);

    [Fact]
    public void Items_takes_a_filter()
    {
        Assert.Equal(new ItemsTypesParams { NameContains = "iron ore", Limit = 5 }, InventoryArgs.Items(Line("items", "iron", "ore", "--limit", "5")));
        Assert.Null(InventoryArgs.Items(Line("items")).NameContains);
        Assert.Throws<FormatException>(() => InventoryArgs.Items(Line("items", "--limit", "0")));
    }

    [Fact]
    public void Targets_are_entities_or_blocks()
    {
        var read = Line("inventory", "player:local", "--index", "1");
        Assert.Equal("inventory", read.CommandResult.Command.Name);
        Assert.Equal(new InventoryTarget { Entity = "player:local", Index = 1 }, InventoryArgs.Get(read));
        Assert.Equal("id:45:1", InventoryArgs.Get(Line("inventory", "45:1")).Entity);

        var block = InventoryArgs.Get(Line("inventory", "Blue", "Ship", "--cell", "1", "-2", "3"));
        Assert.Equal("name:Blue Ship", block.Grid);
        Assert.Equal([1, -2, 3], block.Cell!);
        Assert.Equal("Cargo", InventoryArgs.Get(Line("inventory", "5:1", "--name", "Cargo")).Name);

        Assert.Throws<FormatException>(() => InventoryArgs.Get(Line("inventory")));
        Assert.Throws<FormatException>(() => InventoryArgs.Get(Line("inventory", "5:1", "--index", "1.5")));
        Assert.Throws<FormatException>(() => InventoryArgs.Get(Line("inventory", "5:1", "--index", "-1")));
    }

    [Fact]
    public void Add_needs_item_and_amount()
    {
        var args = Line("inventory", "add", "player:local", "--item", "Iron Ore", "--amount", "2.5", "--all-or-nothing");
        Assert.Equal("add", args.CommandResult.Command.Name);
        var p = InventoryArgs.Add(args);
        Assert.Equal("Iron Ore", p.Item);
        Assert.Equal(2.5, p.Amount);
        Assert.True(p.AllOrNothing);

        Assert.Contains("--item", Assert.Throws<FormatException>(() => InventoryArgs.Add(Line("inventory", "add", "7:1", "--amount", "1"))).Message);
        foreach (string bad in new[] { "0", "-5", "NaN", "all", "1,5" })
            Assert.Throws<FormatException>(() => InventoryArgs.Add(Line("inventory", "add", "7:1", "--item", "x", "--amount", bad)));
    }

    [Fact]
    public void Remove_all_must_be_said()
    {
        Assert.Contains("--amount all", Assert.Throws<FormatException>(() => InventoryArgs.Remove(Line("inventory", "remove", "7:1", "--item", "x"))).Message);
        Assert.Null(InventoryArgs.Remove(Line("inventory", "remove", "7:1", "--item", "x", "--amount", "all")).Amount);
        Assert.Equal(3, InventoryArgs.Remove(Line("inventory", "remove", "7:1", "--item", "x", "--amount", "3")).Amount);
        Assert.True(InventoryArgs.Remove(Line("inventory", "remove", "--everything", "7:1")).Everything);
        Assert.Throws<FormatException>(() => InventoryArgs.Remove(Line("inventory", "remove", "7:1")));
        Assert.Throws<FormatException>(() => InventoryArgs.Remove(Line("inventory", "remove", "7:1", "--everything", "--item", "x")));
        Assert.Throws<FormatException>(() => InventoryArgs.Remove(Line("inventory", "remove", "7:1", "--everything", "--amount", "all", "--item", "x")));
    }

    [Fact]
    public void Move_has_its_own_options_for_each_side()
    {
        var p = InventoryArgs.Move(Line("inventory", "move", "name:Ship", "--name", "Cargo", "--index", "0",
            "--to", "name:Base", "--to-cell", "4", "5", "-6", "--to-index", "1", "--item", "Iron", "--amount", "all", "--conveyors"));
        Assert.Equal(("name:Ship", "Cargo", 0), (p.From.Grid, p.From.Name, p.From.Index));
        Assert.Equal(("name:Base", 1), (p.To.Grid, p.To.Index));
        Assert.Equal([4, 5, -6], p.To.Cell!);
        Assert.Null(p.Amount);
        Assert.True(p.Conveyors);

        Assert.Equal("player:local", InventoryArgs.Move(Line("inventory", "move", "7:1", "--to", "player:local", "--item", "x", "--amount", "1")).To.Entity);
        Assert.Contains("--to", Assert.Throws<FormatException>(() => InventoryArgs.Move(Line("inventory", "move", "7:1", "--item", "x", "--amount", "1"))).Message);
    }
}
