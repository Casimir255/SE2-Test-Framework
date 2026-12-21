using SE2.TestFramework.Mods;
using Xunit;

namespace SE2.TestFramework.Sdk;

/// <summary>
/// Checks a content mod in a test: its files with <see cref="NoErrors"/>, which doesn't need the game, and the mod in the
/// game with <see cref="ModCheck"/> and <see cref="AssertPassed"/>:
/// <code>
/// public sealed class Game : Se2GameFixture
/// {
///     protected override Se2GameOptions Options => new() { Mods = { @"D:\Mods\MyMod" } };
/// }
///
/// public sealed class MyModTests(Game game) : IClassFixture&lt;Game&gt;
/// {
///     [Fact]
///     public Task Everything_in_the_mod_works() => ModCheck.RunAsync(game.Client, @"D:\Mods\MyMod").AssertPassed();
/// }
/// </code>
/// </summary>
public static class ModAssert
{
    /// <summary>Fails if a definition failed or the mod has a problem. Returns the result, for what was skipped.</summary>
    public static async Task<ModCheckResult> AssertPassed(this Task<ModCheckResult> check)
    {
        ModCheckResult result = await check;
        result.AssertPassed();
        return result;
    }

    /// <inheritdoc cref="AssertPassed(Task{ModCheckResult})"/>
    public static void AssertPassed(this ModCheckResult result)
    {
        if (!result.Passed)
            Assert.Fail($"The mod {result.Mod ?? result.Folder} failed its check:{Environment.NewLine}{result}");
    }

    /// <summary>Fails if <see cref="ModLint"/> finds an error in the mod folder. Returns the result, for its warnings and definitions.</summary>
    public static ModLintResult NoErrors(string folder, ModLintOptions? options = null)
    {
        ModLintResult result = ModLint.Check(folder, options);
        var errors = result.Errors.ToList();
        if (errors.Count > 0)
            Assert.Fail($"{errors.Count} errors in the mod {folder}:{Environment.NewLine}{string.Join(Environment.NewLine, errors)}");
        return result;
    }
}
