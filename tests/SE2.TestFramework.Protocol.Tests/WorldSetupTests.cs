using System.Text.Json;
using SE2.TestFramework.Agent;
using SE2.TestFramework.Cli;
using SE2.TestFramework.Protocol;
using Xunit;

namespace SE2.TestFramework.Protocol.Tests;

/// <summary>World setup: finding mods by id or name, the wire format, and the CLI arguments.</summary>
public class WorldSetupTests
{
    private static readonly ModInfo Lights = new() { Id = "11111111-1111-1111-1111-111111111111", Name = "Better Lights", Path = @"C:\mods\Lights" };
    private static readonly ModInfo LightsWorkshop = Lights with { Source = ContentSources.Workshop, WorkshopId = "3400000001", Path = null };
    private static readonly ModInfo Doors = new() { Id = "22222222-2222-2222-2222-222222222222", Name = "Doors", Source = ContentSources.Workshop, WorkshopId = "3400000002" };
    private static readonly ModInfo Waiting = new() { Id = "33333333-3333-3333-3333-333333333333", Name = "Big Ships", Source = ContentSources.Workshop, WorkshopId = "3400000003", Problem = "not downloaded" };
    private static readonly ModInfo[] Known = [Lights, LightsWorkshop, Doors, Waiting];

    [Theory]
    [InlineData("doors")]
    [InlineData("22222222-2222-2222-2222-222222222222")]
    [InlineData("3400000002")]
    [InlineData("workshop:Doors")]
    [InlineData(" WORKSHOP: 3400000002 ")]
    public void Mods_are_found_by_id_workshop_id_or_name(string wanted) =>
        Assert.Same(Doors, Assert.Single(ModFinder.Resolve(Known, [wanted])));

    [Fact]
    public void Mods_keep_their_order_and_are_taken_once()
    {
        var mods = ModFinder.Resolve(Known, ["Doors", "local:better lights", "3400000002"]);
        Assert.Equal([Doors, Lights], mods);
        Assert.Empty(ModFinder.Resolve(Known, []));
    }

    [Theory]
    [InlineData("nope", ErrorCodes.NotFound, "No mod 'nope'")]
    [InlineData("local:doors", ErrorCodes.NotFound, "mods.list")]
    [InlineData("Better Lights", ErrorCodes.InvalidParams, "ambiguous")]
    [InlineData("11111111-1111-1111-1111-111111111111", ErrorCodes.InvalidParams, "item 3400000001")]
    [InlineData("big ships", ErrorCodes.InvalidParams, "not downloaded")]
    public void Unknown_ambiguous_and_missing_mods_are_errors(string wanted, int code, string message)
    {
        var ex = Assert.Throws<RpcException>(() => ModFinder.Resolve(Known, ["doors", wanted]));
        Assert.Equal(code, ex.Code);
        Assert.Contains(message, ex.Message);
    }

    [Fact]
    public void One_project_from_two_sources_is_an_error() =>
        Assert.Contains("same project", Assert.Throws<RpcException>(() =>
            ModFinder.Resolve(Known, ["local:Better Lights", "workshop:Better Lights"])).Message);

    [Fact]
    public void An_id_wins_over_a_name()
    {
        var odd = new ModInfo { Id = "44444444-4444-4444-4444-444444444444", Name = "3400000002" };
        Assert.Same(Doors, Assert.Single(ModFinder.Resolve([odd, Doors], ["3400000002"])));
    }

    [Fact]
    public void Old_requests_and_replies_stay_the_same()
    {
        Assert.Equal("""{"save":"a"}""", JsonSerializer.Serialize(new WorldLoadParams { Save = "a" }, Json.Options));
        Assert.Equal("""{"scenario":"a"}""", JsonSerializer.Serialize(new WorldCreateParams { Scenario = "a" }, Json.Options));
        Assert.DoesNotContain("mod", JsonSerializer.Serialize(new WorldStateResult { State = "menu" }, Json.Options));
        // An older agent sends no source: its blueprints are all local.
        Assert.Equal(ContentSources.Local, JsonSerializer.Deserialize<BlueprintInfo>("""{"key":"k","name":"n"}""", Json.Options)!.Source);
        // No mods is not the same as the world's own mods.
        Assert.Equal("""{"save":"a","mods":[]}""", JsonSerializer.Serialize(new WorldLoadParams { Save = "a", Mods = [] }, Json.Options));
    }

    [Fact]
    public void Params_are_checked()
    {
        Assert.Null(new WorldModeParams().Validate());
        Assert.Null(new WorldModeParams { Mode = "Survival" }.Validate());
        Assert.False(JsonSerializer.Deserialize<WorldModeParams>("""{"mode":"creative"}""", Json.Options)!.Force); // the player's own world stays safe
        Assert.Contains("creative or survival", new WorldModeParams { Mode = "easy" }.Validate());
        Assert.Contains("creative or survival", new WorldLoadParams { Mode = "" }.Validate());
        Assert.Contains("empty", new WorldCreateParams { Mods = ["a", " "] }.Validate());
        Assert.Null(new WorldCreateParams { Mods = ["a"], Mode = "creative" }.Validate());
    }

    [Fact]
    public void World_mode_shows_or_sets()
    {
        Assert.Null(WorldSetupArgs.NewMode(CommandLine.Parse("world", "mode")));
        Assert.Equal("survival", WorldSetupArgs.NewMode(CommandLine.Parse("world", "mode", "Survival", "--json")));
        Assert.Throws<FormatException>(() => WorldSetupArgs.NewMode(CommandLine.Parse("world", "mode", "hard")));
        Assert.Throws<FormatException>(() => WorldSetupArgs.NewMode(CommandLine.Parse("world", "mode", "creative", "survival")));
        Assert.Equal("mods", CommandLine.Parse("mods", "--json").CommandResult.Command.Name);
    }

    [Fact]
    public void Load_and_create_take_mode_and_mods()
    {
        var load = WorldSetupArgs.Load(CommandLine.Parse("world", "load", "My", "Save", "--mod", "Better Lights", "--mode", "creative", "--mod", "3400000002"));
        Assert.Equal("My Save", load.Save);
        Assert.Equal("creative", load.Mode);
        Assert.Equal(["Better Lights", "3400000002"], load.Mods!);

        var create = WorldSetupArgs.Create(CommandLine.Parse("world", "create", "Empty World", "--name", "Test", "--mode", "SURVIVAL"));
        Assert.Equal(("Empty World", "Test", "survival"), (create.Scenario, create.Name, create.Mode));
        Assert.Null(create.Mods);

        Assert.Throws<FormatException>(() => WorldSetupArgs.Load(CommandLine.Parse("world", "load", "x", "--mode", "hard")));
        Assert.Throws<FormatException>(() => WorldSetupArgs.Create(CommandLine.Parse("world", "create", "--mod", "x")));
    }
}
