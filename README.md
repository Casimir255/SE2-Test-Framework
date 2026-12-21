# SE2 Test Framework

Test Space Engineers 2 plugins and mods without playing by hand. An xUnit test, or you on the command line,
drives a real SE2 client: load a world, spawn grids, move the player, control blocks and ships, step the
simulation, and check the result and the game's log.

## Requirements

- Windows with a GPU and a desktop session
- Space Engineers 2 from Steam (made for game build 4.1.1.97)
- .NET SDK 9 or newer, and git
- Only for work on the agent: `ilspycmd` and Keen's
  [PrototypeEngineers skill](https://github.com/KeenSoftwareHouse/Se2PrototypeHubandSkill)

**Safety:** a plugin runs inside the game with the same access to your PC as any program you start.
Only run builds you trust, and back up saves you care about.

## Quick start

Close the game, then run these from the repo folder:

```powershell
tools\install-cli.ps1                              # installs se2test as a dotnet global tool
se2test launch --scenario EmptyWorld --wait 180    # builds the agent, starts the game in a throwaway world
```

Without the [one-time setup](#one-time-setup), Steam asks you to accept the custom launch arguments, and the game does
not start until you do. Then:

```powershell
se2test ping
se2test entities --limit 20
se2test blueprints
se2test spawn --blueprint "My Rover" --at 0,100,0 --name "Test Ship"
se2test teleport --to name:"Test Ship" --offset 0,20,0
se2test world unload
```

More: [CLI reference](docs/cli.md) and [troubleshooting](docs/troubleshooting.md).

## One-time setup

So that Steam doesn't ask at every launch:

1. Run `se2test setup`. `tools\install-cli.ps1` already did, so its output has the line too.
2. In Steam: right-click Space Engineers 2 > Properties > General > Launch Options. Paste the line that `setup` printed,
   with its quotes (it is also in `launch-options.txt` next to the loader). It looks like this, with your own folder:

   ```
   "-plugins:C:\Users\X\AppData\Local\se2-test-framework\loader\SE2.TestFramework.Loader.dll"
   ```

   If there is text already, put the line after it, with a space. If that text has a `-plugins:` argument, put the line
   right in front of that one: the game only reads the first, and the loader then loads the others.

The line loads a tiny plugin at every start of the game, also when you play. It does nothing unless `se2test launch`, a
test or the MCP server is waiting for the game right then. `se2test setup --check` tells whether it is installed and
has been used.

**To remove it,** delete the line in Steam first, then run `se2test setup --remove`. With the line but without the file,
the game shows a message box and closes. se2test never changes Steam's settings itself.

Details: [how the loader works](docs/cli.md#setup-and-the-loader).

## Writing a plugin test

In the plugin, reference `SE2.TestFramework.Extensibility` and mark static methods with `[TestRpc]`:

```csharp
[TestRpc("sample.getState")]
private static State GetState() => new(SamplePlugin.SpeedLimit, SamplePlugin.Greetings);

[TestRpc("sample.setSpeedLimit")]
private static void SetSpeedLimit(double value) => SamplePlugin.SetSpeedLimit(value);
```

In an xUnit project, reference `SE2.TestFramework.Sdk`:

```csharp
public sealed class Game : Se2GameFixture
{
    private static string PluginPath => typeof(Game).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "PluginPath").Value!;

    protected override Se2GameOptions Options => new() { Plugins = { PluginPath } };
}

[CollectionDefinition("game")]
public sealed class GameCollection : ICollectionFixture<Game>;

[Collection("game")]
public sealed class SamplePluginTests(Game game, ITestOutputHelper output) : Se2Test(game, output)
{
    private sealed record State(double SpeedLimit, int Greetings);

    [Fact]
    public async Task Speed_limit_can_be_changed()
    {
        await Game.CallPluginAsync("sample.setSpeedLimit", new { value = 42.5 });
        var state = await Game.CallPluginAsync<State>("sample.getState");
        Assert.Equal(42.5, state!.SpeedLimit);
    }
}
```

This is part of the code in [samples](samples). `PluginPath` is set in the test's project file; a plain path works
too. The fixture starts the game once and closes it without saving. A test also fails if the game logged an error
during it. Run the sample with `dotnet test samples\SamplePlugin.Tests`. **This starts the game.**

Details: [test methods and threads](docs/cli.md#test-methods-in-a-plugin), [SDK options](docs/cli.md#test-sdk-options),
[what counts as an error](docs/troubleshooting.md#what-counts-as-an-error).

## Use it from Claude (MCP)

`se2test-mcp` is an MCP server with 48 tools, so Claude or any MCP client can run the same commands. Opening this
repo in Claude Code offers the server from `.mcp.json`. Or run `tools\install-mcp.ps1`, then
`claude mcp add se2 -- se2test-mcp`. It never saves, only closes a game it started, and doesn't change a world you opened yourself. Details: [MCP server](docs/mcp.md).

## Commands

| Group | What it does |
|---|---|
| [Launch and status](docs/cli.md#launch-and-status) | Start the game with the agent and your plugins, check that it answers |
| [Worlds and mods](docs/cli.md#worlds-and-mods) | List, load, create and unload worlds, set the game mode, list mods |
| [Mods](docs/cli.md#mods) | Check a content mod's files, then every block and item of it in the game |
| [Simulation and waiting](docs/cli.md#simulation-and-waiting) | Pause, step and resume, wait for a condition |
| [Entities and blueprints](docs/cli.md#entities-and-blueprints) | Find, spawn and delete grids, save blueprints |
| [Player and character](docs/cli.md#player-and-character) | Teleport, sit, respawn, health, oxygen, jetpack |
| [Blocks and power](docs/cli.md#blocks-and-power) | List, change, place, damage and repair blocks, switch grid power |
| [Inventory](docs/cli.md#inventory) | List item types; add, remove and move items |
| [Ships](docs/cli.md#ships) | Thrust, turn, dampeners, velocity, static grids |
| [Environment](docs/cli.md#environment) | Gravity, rays, planets, terrain, air |
| [Events and screenshots](docs/cli.md#events-and-screenshots) | Read or wait for events, save a picture |
| [Plugins, logs and errors](docs/cli.md#plugins-logs-and-errors) | Call your plugin's test methods, read logs, find errors |
| [Record a test](docs/cli.md#record-a-test) | Record what you do, and get a C# test of it |

## Architecture

![Architecture: tests, CLI and MCP server use one client, which talks to the agent plugin inside the game](docs/architecture.svg)

Tests, the `se2test` commands and Claude all use the same client, which talks to a plugin inside the game over local JSON-RPC.

Each game call is its own feature, so a game update turns off one command with a
clear message instead of crashing. `dotnet test SE2.TestFramework.sln` runs the offline tests: it never starts the
game, but building needs SE2 installed. See the [project list](docs/cli.md#projects).

## Status and roadmap

- **Done:** world control, plugin testing, gameplay commands, MCP server, and developer tools (plugin conflict check, mod
  file checker, mod tests, record to test).
- **Next:** CI on a self-hosted Windows runner with SE2 installed, with
  compat checks after Steam updates.
- **Not done:** JUnit output, low graphics settings for speed.
- **Later:** multiplayer, dedicated server and the official code ModAPI, once Keen ships them.

## Known limitations

- Client only, single player. SE2 has no dedicated server yet, and multiplayer is only a public playtest.
- Not run in the game yet: starting through the loader ([one-time setup](#one-time-setup)), Workshop blueprints, respawning
  with a home point set, and the MCP server's refusals in a world the player opened.
- Blueprints and worlds saved by a newer game build don't load in an older one.
- SE2 has no simulation speed setting. You can pause and step, not speed up.
- Without the one-time setup, someone at the PC must accept Steam's launch prompt.
- The MCP server does not change a world the player opened, unless it runs with `--allow-own-world`. It never uses
  `--force`, so it cannot unload that world or change its mode.
- A plugin's own log file is only read if the plugin uses `SE2Core.Log`.

## Licence

TBD. The agent uses [Harmony](https://github.com/pardeike/Harmony)
([MIT licence](src/SE2.TestFramework.Agent/tools/0Harmony-LICENSE.txt)), and Keen's SE2Core from the
PrototypeEngineers skill ([MIT licence](src/SE2.TestFramework.Agent/tools/SE2Core-LICENSE.txt)).
