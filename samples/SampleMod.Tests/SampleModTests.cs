using System.Reflection;
using SE2.TestFramework.Mods;
using SE2.TestFramework.Sdk;
using Xunit;

namespace SampleMod.Tests;

/// <summary>Starts the game once, in a throwaway world with the mod.</summary>
public sealed class Game : Se2GameFixture
{
    public static string ModFolder => typeof(Game).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "ModFolder").Value!;

    protected override Se2GameOptions Options => new() { Mods = { ModFolder } };
}

public sealed class SampleModTests(Game game) : IClassFixture<Game>
{
    [Fact]
    public async Task Everything_in_the_mod_works()
    {
        ModCheckResult result = await ModCheck.RunAsync(game.Client, Game.ModFolder).AssertPassed();
        // The block and the item were really used, not only loaded.
        Assert.Equal(0, result.Skipped);
    }
}
