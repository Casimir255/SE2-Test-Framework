# se2test CLI reference

Back to the [README](../README.md). Problems: [troubleshooting](troubleshooting.md).

`se2test <command> --help` lists every option. Made for game build 4.1.1.97. Every command group has been run in the
game. The few parts that have not are in the README's [known limitations](../README.md#known-limitations).

- [Basics](#basics)
- [Launch and status](#launch-and-status)
- [Worlds and mods](#worlds-and-mods)
- [Mods](#mods)
- [Simulation and waiting](#simulation-and-waiting)
- [Entities and blueprints](#entities-and-blueprints)
- [Player and character](#player-and-character)
- [Blocks and power](#blocks-and-power)
- [Inventory](#inventory)
- [Ships](#ships)
- [Environment](#environment)
- [Events and screenshots](#events-and-screenshots)
- [Plugins, logs and errors](#plugins-logs-and-errors)
- [Record a test](#record-a-test)
- [Test methods in a plugin](#test-methods-in-a-plugin)
- [Test SDK options](#test-sdk-options)
- [JSON-RPC methods](#json-rpc-methods)
- [Projects](#projects)

## Basics

Options every command has:

| Option | Meaning |
|---|---|
| `--json` | Print raw JSON instead of a table |
| `--endpoint <file>` | Agent endpoint file (default `%LOCALAPPDATA%\se2-test-framework\agent.json`) |
| `--timeout <seconds>` | Request timeout (default 30) |
| `--help` | Help for the command |

`se2test --version` prints the version.

**Selectors** name an entity:

| Selector | Meaning |
|---|---|
| `id:45:1` or `45:1` | Entity id. Ids change every time a world loads |
| `name:"Blue Ship"` | Grid or player name |
| `player:local` | The local player |

A **block** is named by its own id, or by its grid plus `--cell x,y,z` or `--name "<block name>"`. `--cell` is the
block's first occupied cell, the one `blocks` prints.

**Exit codes:** 0 ok, 1 agent or game error, 2 usage error. `errors` exits with 1 if errors were logged,
`patches --conflicts` if there is a conflict, `patches --dll` if a file can't be read. `wait` and `events wait` exit with 1 if the time runs out.

Options work anywhere on the line. Positions are world metres.

## Launch and status

| Command | What it does |
|---|---|
| `setup` | Once: install the loader, so that Steam doesn't ask at every launch. See [below](#setup-and-the-loader) |
| `launch` | Build and deploy the agent and start SE2 with it |
| `ping` | Agent and game status, and which features are on |

`launch` options:

| Option | Meaning |
|---|---|
| `--plugin <dll>` | Plugin to test. May be repeated |
| `--scenario <name>` | Start straight into a new world, autosave off |
| `--world <save>` | Start straight into a save, autosave off |
| `--mod <folder>` | Load the world with the content mod in this folder. May be repeated. See [Mods](#mods) |
| `--skip-lint` | With `--mod`: start also if `mod lint` finds errors, or the mod is not built |
| `--wait <seconds>` | Wait until the agent answers |
| `--no-build` | Use the agent as built before |
| `--agent-dir <dir>` | Folder of the agent |
| `--crash-reports` | Let the game send Keen its report on exit (off by default) |
| `--direct` | Start the game with arguments, also when the loader is set up. Steam asks to accept them |

```powershell
se2test launch --wait 180
se2test launch --scenario EmptyWorld --wait 180
se2test launch --plugin C:\path\to\MyPlugin.dll --scenario EmptyWorld --wait 180
se2test ping
```

- Close the game first.
- Give `--world` or `--scenario`, not both.
- `launch` finds the agent project from the current folder. Run it from the repo, pass
  `--agent-dir src\SE2.TestFramework.Agent`, or set the variable `SE2TEST_AGENT_DIR` to that folder.
- With the loader, `launch` always waits until the game has taken the request, and says why if it doesn't. With `--wait` it
  also waits for the world.
- It wraps `src\SE2.TestFramework.Agent\run-game.ps1`.
- Without installing the CLI: `dotnet run --project src\SE2.TestFramework.Cli -- launch --wait 180`.
- Once the engine is up, the agent writes its port and token to `agent.json` (see `--endpoint`).

### Setup and the loader

| Command | What it does |
|---|---|
| `setup` | Build the loader plugin, copy it to `%LOCALAPPDATA%\se2-test-framework\loader`, and print the line for Steam's Launch Options |
| `setup --check` | Is it installed, and did a run ever go through it? Exits with 1 if it is not installed or can't be used |
| `setup --remove` | Delete it. Delete the line in Steam first: it asks whether you did. `--yes` answers that |

`setup` takes `--agent-dir` and `--no-build` like `launch`. Run it again after updating this repo, with the game closed:
the game locks the loader. The line stays the same. You paste it by hand, see [One-time setup](../README.md#one-time-setup);
se2test can't see whether it is there.

What happens at a launch:

1. `launch` writes `%LOCALAPPDATA%\se2-test-framework\launch-request.json`: the agent, your plugins, mod folders, the world.
2. It has Steam start the game, without arguments, so Steam has nothing to ask.
3. The loader takes the request, which deletes it. It switches reports to Keen off, adds the mod folders, loads the
   plugins, and writes `launch-result.json`.
4. The game starts into its menu, and the agent loads the world, with autosave off for that world only. A world you open
   yourself later autosaves as usual. If the agent can't stop autosaves, or the reports are still on, it loads no world in
   that game, and `launch` and `world state` say so.

Good to know:

- **A request works once, for two minutes, and only while the se2test that made it is waiting.** If Steam takes longer (an
  update, a cloud sync, a question), or you stop `launch` with Ctrl+C, it takes the request back. The game then starts
  normally. Close it and launch again. A second `launch` is refused meanwhile.
- **A bad request is deleted** (expired, damaged, another version, a path that is not a DLL on a local drive), and the game
  plays normally. `loader\loader.log` says why.
- **Who can use it:** whatever can write the request can run code in your game. It has to run as you, or as an
  administrator, and could then start any program anyway. The loader refuses a folder that others can write to, or that
  is a link; `setup` repairs the rights.
- **Reports to Keen:** the game marks its reports with "a plugin is loaded", now also those of your normal sessions.
- **Not in the compat check:** the loader uses a few game types, without `SE2Core`. If a game update changes one of them, the
  loader does nothing and says so in its result, and `--direct` still works. If an update changes how the game loads
  plugins at all, the game crashes at start, with or without a request: delete the line in Steam until se2test is updated.
- **More than one `-plugins:` argument:** the game only reads the first. If that is the loader's, the loader adds the
  plugins of the others, for `--direct` and for your own. This is the one thing it does without a request, and only when
  there is a second such argument.

## Worlds and mods

| Command | What it does | Options |
|---|---|---|
| `world state` | The current world (default) | |
| `world list` | Saves and scenarios | |
| `world load <save>` | Load a save, autosave off | `--mode`, `--mod` |
| `world create <scenario>` | Create a world from a scenario | `--name`, `--mode`, `--mod` |
| `world mode [creative\|survival]` | Show the mode of the whole world, or set it | `--force` |
| `world unload` | Back to the menu. Never saves | `--force` |
| `mods` | Content mods on this PC, and those active in the loaded world | |

```powershell
se2test world list
se2test world create EmptyWorld --mode creative
se2test world mode survival
se2test mods
se2test world load "<save>" --mod "<mod>"
se2test world unload
```

- Worlds the agent loads never autosave. SE2 autosaves a scenario right after loading it (that is how an
  "Empty World" save appears), so the agent skips autosaves while its world is up. `launch --direct`
  with `--scenario` or `--world` uses the game's own `-noAutosave` switch, which also stops the autosaves of a world you open
  later in that game. Manual saves still write.
- A world is the agent's only while the game still has the one the agent's own load made, and says it was loaded from the
  save or scenario the agent asked for. Anything else is the player's: a world they open meanwhile (also the same save),
  the agent's world once they save it under a name of their own, and any world the game doesn't say enough about. When a
  load fails, the agent never closes what is open.
- A load that fails ends with the game's error. The game may still show its error dialog then: close it to get back to
  the menu.
- `world unload` refuses the player's own world unless you pass `--force`.
- `world mode` refuses to change a world the agent did not load unless you pass `--force`: the next save would
  keep the mode.
- `--mod` takes an id or name from `mods` and may be repeated. The mods must already be on this PC. They replace
  the world's own mod list. A new local mod shows up after a game restart (`launch --mod` finds any folder). When a Workshop mod loads, the game
  itself asks Steam to check it for updates.

## Mods

| Command | What it does | Options |
|---|---|---|
| `mod lint <folder>` | Find broken files in a content mod. The game doesn't have to run | `--game` |
| `mod check <folder>` | Use every block and item of the mod in the running game | |

### Test a mod in the game

```powershell
se2test launch --mod "D:\Mods\MyMod"      # starts EmptyWorld with the mod, or --scenario / --world
se2test mod check "D:\Mods\MyMod"
```

`launch --mod` starts the game into its menu, and the agent then loads the world with the mods. It waits for that, for
300 seconds or `--wait`.

- **Nothing is written.** The game gets the folder that holds the mod from the loader, or as an argument
  (`-globalProjectDirs:`), for this run only. The VRage Hub's list of local mods (`%APPDATA%\SpaceEngineers2\Temp\LocalMods\ModIndex`) is only read. The
  game itself may create an empty `Content` folder in a mod project without one, also in those next to the mod.
- Refused before the game starts: lint errors, a mod that is not built, a folder that isn't named like its `.vrgproj`
  file, a project file without `Version` or with another `Type` than `Mod`, a mod directly on a drive, a `;` in the path,
  and a second project with the same id where the game would find it.
- If `Assets` changed after the last build, it warns: the game loads the built `Content`. `mod check` then fails.

`mod check` needs a world the agent loaded, with the mod active and not paused. It never runs in the player's own world.
For each definition it says passed, failed or skipped, and why:

1. Every definition is loaded from this mod, as the expected type. For a file that changes a definition of the game, the
   game must have applied it. If the game can't tell, the definition is skipped.
2. Every block becomes a grid of its own, 1000 m above the player, without a blueprint. It must be fully built and
   functional. Then it is removed, and the grid is deleted, also after a failure. A block only the client's half uses, or
   that no prefab uses, is skipped.
3. Every item goes into the player's inventory and out again. If no inventory takes it, it is skipped.
4. No errors about the mod in the log. One during a step belongs to that definition, earlier ones to the definition they
   name, or to the mod. An error is about the mod when it has the mod's folder, project id or GUIDs in it, or one of its
   files while no other project's file is named. Other errors, also those with only the mod's name, are warnings: they
   don't fail the check.
5. The build is current: `Assets` not newer than `Content`, and `Content` not newer than the game's start.

If the player opens another world meanwhile, the check stops. The agent then refuses to change or delete anything.
The same message is listed once with a count, and only the first five different ones.

It doesn't test mount points, recipes, or how a block looks. Exit codes: 0 no failures, 1 failures or the mod can't be
checked here, 2 usage error.

In an xUnit test, with the SDK (the whole project is in `samples\SampleMod.Tests`):

```csharp
public sealed class Game : Se2GameFixture
{
    protected override Se2GameOptions Options => new() { Mods = { @"D:\Mods\MyMod" } };
}

public sealed class MyModTests(Game game) : IClassFixture<Game>
{
    [Fact]
    public Task Everything_in_the_mod_works() => ModCheck.RunAsync(game.Client, @"D:\Mods\MyMod").AssertPassed();
}
```

#### Building a mod

The game loads `Content`, not `Assets`. Without `Content\definitionsets.vrb` it loads no definition of the mod (MOD004).
Keen's VRage editor writes that folder. The content builder that comes with the game doesn't run without the editor: it
needs `VRage.Plugin.Editor.dll`.

`samples\SampleMod.Build` writes `definitionsets.vrb` and `contentcache.vrb` with the installed game's own library, for a
mod with only plain definitions (`.def`), like `samples\SampleMod`. Partial definitions, models and textures need the
editor.

### Check a mod's files

```powershell
se2test mod lint "D:\Mods\MyMod"
se2test mod lint "D:\Mods\MyMod" --json
```

- The folder is the one with the `.vrgproj` file. `Assets` is checked, or `Content` in a mod that comes without it.
- Exit codes: 0 no errors (there may be warnings), 1 errors, 2 usage error.
- `--game` names the `SpaceEngineers2` folder. The default is the Steam install. Without the game, types and
  references are not checked (MOD005).
- The first run reads the game's files and keeps an index in `%LOCALAPPDATA%\se2-test-framework`, one per game
  build. Nothing is written to the game's folder.
- The game's own content gives no errors, only five warnings for references that lead nowhere.

| Code | Level | Meaning |
|---|---|---|
| MOD001 | error | No `.vrgproj` file |
| MOD002 | error | More than one `.vrgproj` file |
| MOD003 | error | The project file can't be read, is no project, or has no GUID |
| MOD004 | warning | The mod is not built (`definitionsets.vrb` or `contentcache.vrb` missing), so its definitions don't load |
| MOD005 | warning | The game was not found |
| MOD006 | warning | A DLL, a script or `contentcache.vrb` can't be read (damaged or in use). What it would add is not checked |
| MOD010 | error | Invalid JSON, or a byte order mark. The game allows no comments or trailing commas |
| MOD011 | error | `$Bundles`, `$Type` or `$Value` missing, wrong or not in this order |
| MOD012 | error | GUID missing or invalid |
| MOD013 | error | A definition's GUID differs from the one in its `.meta` file |
| MOD020 | error | Unknown type, or not a type for this file |
| MOD021 | error | `$Bundles` doesn't list the type's bundle |
| MOD022 | warning | Saved with a newer game than the installed one |
| MOD023 | error | The type has no such property. The game then loads no world with the mod |
| MOD024 | error | Wrong kind of value, for example a text for a number, a number outside the range of its type, or an unknown enum value |
| MOD030 | error | Two files with the same GUID |
| MOD031 | error | The GUID belongs to a file of the game. This does not replace it: use a partial definition (`.partialdef`) |
| MOD040 | error | A referenced definition is neither in the mod nor in the game. A warning in a changed list entry |
| MOD041 | error | The referenced definition has the wrong type |
| MOD042 | warning | A referenced asset (`{G}...`) is neither in the mod nor in the game |
| MOD043 | error | A partial definition's base is missing or unknown |
| MOD050 | error | A file named by path is missing, or the path leads out of the mod. A warning for a `.meta` file or a built file list that names a missing file |
| MOD051 | warning | Upper and lower case differ from the file's name |

If the mod depends on other mods, missing references are only warnings, because those mods are not checked.

In an xUnit test, with the SDK:

```csharp
[Fact]
public void ModFilesAreFine() => ModAssert.NoErrors(@"..\..\..\..\MyMod");
```

`ModLint.Check(folder)` returns the problems instead. `ModFolder.Load(folder)` lists the mod's definitions: GUID, type,
file, display name, and whether it is a block, item or prefab.

## Simulation and waiting

| Command | What it does | Options |
|---|---|---|
| `sim state` | Paused or running, and the tick (default) | |
| `sim pause` | Pause | |
| `sim resume` | Resume | |
| `sim step <frames>` | Step server ticks while paused (default 1) | |
| `wait exists <selector>` | Until the entity exists | `--for` |
| `wait gone <selector>` | Until it is gone | `--for` |
| `wait near <selector>` | Until it is within `--radius` of `--point` | `--point`, `--radius`, `--for` |
| `wait slow <selector>` | Until its speed is at most `--max` | `--max`, `--for` |
| `wait fast <selector>` | Until its speed is at least `--min` | `--min`, `--for` |

```powershell
se2test sim pause
se2test sim step 60
se2test sim resume
se2test wait near player:local --point 0,120,0 --radius 5 --for 10
```

- `sim step N` advances exactly N server ticks. The server ticks at most once per frame.
- SE2 has no simulation speed setting, so `sim state` reports no speed. The tick count is the agent's own:
  unpaused server ticks since it started.
- `wait` checks after every server tick, so a paused game never meets a condition. `--for` is in seconds
  (default 10).

## Entities and blueprints

| Command | What it does | Options |
|---|---|---|
| `entities` | List world entities (server session) | `--type`, `--select`, `--near`, `--radius`, `--limit`, `--components`, `--children` |
| `get <selector>` | One entity with orientation and velocity | `--components` |
| `delete <selector>` | Delete a grid and the grids attached to it | |
| `blueprints list` | Blueprints that `spawn` can use (default) | |
| `blueprints create <selector>` | Save a grid as a new local blueprint | `--name` (required) |
| `spawn <blueprint>` | Paste a blueprint as new grids, fully built | `--blueprint`, `--at` (required), `--name` |
| `spawn --block <type>` | Make a new grid of one block, without a blueprint | `--at` (required), `--name`, `--static` |

```powershell
se2test entities --limit 20
se2test entities --type character
se2test entities --type grid --near 0,0,0 --radius 500
se2test get name:"Test Ship" --components
se2test blueprints
se2test spawn --blueprint "My Rover" --at 0,100,0 --name "Test Ship"
se2test blueprints create name:"Test Ship" --name "Test Ship copy"
se2test delete name:"Test Ship"
```

- `--type` is part of the type label (CubeGrid, Character, Voxel, Encounter...) or `component:<Name>`.
  `--children` includes blocks. `--limit` defaults to 200.
- `spawn` pastes straight on the server, without the game's collision, PCU and survival-projection checks.
- Local blueprints are in `%APPDATA%\SpaceEngineers2\AppData\Blueprints`. Subscribed Workshop blueprints that Steam
  has downloaded are listed too. `blueprints create` saves no thumbnail.
- `delete` only removes grids, never characters or voxels.

## Player and character

| Command | What it does | Options |
|---|---|---|
| `player` | The local player: name, character, seat | |
| `player sit <block>` | Sit down in a cockpit or seat | `--cell`, `--name` |
| `player stand` | Leave the seat | |
| `player respawn` | Respawn the dead player and wait for the new character | `--at`, `--force` |
| `teleport <x y z>` | Teleport the local player to a point or an entity | `--to`, `--offset` |
| `character [<character>]` | Health, energy, oxygen, hydrogen, movement, jetpack, dampeners, seat | |
| `character set [<character>]` | Change values, in creative too | `--health`, `--energy`, `--oxygen`, `--hydrogen` |
| `character kill [<character>]` | Kill it | |
| `character jetpack [<character>] [on\|off]` | Show the jetpack, or switch it | |

```powershell
se2test teleport 100 50 -20
se2test teleport --to name:"Test Ship" --offset 0,20,0
se2test player sit name:"Test Ship" --name "Cockpit"
se2test player stand
se2test character set --health 50 --oxygen 20
se2test character jetpack on
se2test player respawn --force --at 0,100,0
```

- The `character` commands default to the local player's character.
- `--health` must be above 0. Use `character kill` to kill.
- After a death the game respawns the player by itself within seconds. `player respawn --force` kills and respawns
  in one call.

## Blocks and power

| Command | What it does | Options |
|---|---|---|
| `blocks <grid>` | A grid's blocks: type, cell, health, on/off, name | `--type`, `--name`, `--limit` |
| `block <block>` | One block with its settings | `--cell`, `--name` |
| `block set <block>` | Switch it, rename it, change its settings | `--cell`, `--name`, `--on`, `--off`, `--rename`, `--set` |
| `block types [<name>]` | The block catalogue | `--limit` |
| `block place <grid>` | Add a block to a grid | `--type`, `--cell`, `--forward`, `--up`, `--skip-checks` |
| `block remove <block>` | Remove a block, and say what is left of the grid | `--cell`, `--name` |
| `block damage <block>` | Damage a block | `--cell`, `--name`, `--amount`, `--fraction` |
| `block repair <block>` | Repair and finish a block, no items needed | `--cell`, `--name`, `--ratio` |
| `power <grid> [on\|off]` | Grid switch, resource totals, batteries and tanks | |

```powershell
se2test blocks name:"Test Ship"
se2test block name:"Test Ship" --name "Cockpit"
se2test block set name:"Test Ship" --name "Reactor" --off
se2test power name:"Test Ship"

se2test block types thruster
se2test block place name:"Test Ship" --type "<block type>" --cell 0,2,0 --forward up --up backward
se2test block damage name:"Test Ship" --cell 0,2,0 --fraction 0.5
se2test block repair name:"Test Ship" --cell 0,2,0
se2test block remove name:"Test Ship" --cell 0,2,0
```

- `--set Component.Property=value` changes a setting and may be repeated. `block` prints the settings.
- `--forward` and `--up` say where the block's front and top point on the grid: forward, backward, left, right, up
  or down.
- `--skip-checks` skips the game's placement checks (attached, nothing in the way, limits).
- `block place` makes blocks from nothing, in survival too.
- A damaged block can come loose and become a grid of its own, with new ids (landing gear does). The reply lists it.

## Inventory

| Command | What it does | Options |
|---|---|---|
| `items [<name>]` | The item catalogue: stable name, display name, mass of one unit | `--limit` |
| `inventory <target>` | A character's or block's inventories | `--cell`, `--name`, `--index` |
| `inventory add <target>` | Put items in | `--cell`, `--name`, `--index`, `--item`, `--amount`, `--all-or-nothing` |
| `inventory remove <target>` | Take items out | The options of `add`, and `--everything` |
| `inventory move <target>` | Move items to another inventory | The options of `add`, and `--to` (required), `--to-cell`, `--to-name`, `--to-index`, `--conveyors` |

```powershell
se2test items ore
se2test inventory player:local
se2test inventory add player:local --item "<item>" --amount 10
se2test inventory move player:local --to name:"Test Ship" --to-name "Cargo" --item "<item>" --amount all
```

- A target is `player:local`, a player's name, a character or block id, or a grid with `--cell` or `--name`.
- `--item` takes a stable name, display name or GUID. `--amount all` works for `remove` and `move`.
- `--all-or-nothing` fails instead of doing less than asked. `--everything` empties the inventory.
- `--conveyors` moves only where conveyors connect the two.
- `inventory add` makes items from nothing, in survival too.

## Ships

| Command | What it does | Options |
|---|---|---|
| `ship <grid>` | Mass, motion, dampeners, pilot and thrust | |
| `ship move <grid>` | Fly it without a pilot, and wait until it is done | `--forward`, `--backward`, `--left`, `--right`, `--up`, `--down`, `--pitch`, `--yaw`, `--roll`, `--ticks` |
| `ship rotate <grid>` | Only turn it | `--pitch`, `--yaw`, `--roll`, `--ticks` |
| `ship stop <grid>` | End a running move or rotate | |
| `ship dampeners <grid> [on\|off]` | Show the dampeners, or switch them | |
| `velocity <grid>` | Show the velocity in world space, or set it | `--linear`, `--angular` |
| `static <grid> [on\|off]` | Show whether a grid is static (a station), or change it | |

```powershell
se2test ship name:"Test Ship"
se2test ship move name:"Test Ship" --forward 1 --ticks 120
se2test ship rotate name:"Test Ship" --yaw 0.5 --ticks 60
se2test ship dampeners name:"Test Ship" on
se2test velocity name:"Test Ship" --linear 0,0,-20
se2test static name:"Test Ship" on
```

- Thrust is 0 to 1 along the grid's own axes, not the cockpit's. Turn rates are rad/s: positive pitch is nose up,
  positive yaw and roll are right.
- `--ticks` is how long to hold it: 60 a second, default 60, at most 3600.
- `ship move` is refused while anybody sits on the grid, passengers too.
- `ship move` uses the thrusters, so it needs power and fuel. `velocity` sets the speed directly.
- After `ship stop` the ship keeps its speed unless dampeners are on.

## Environment

| Command | What it does | Options |
|---|---|---|
| `env gravity [<entity>]` | Gravity at an entity or a point | `--at` |
| `env ray [<entity>]` | What a ray hits first | `--at`, `--point`, `--to`, `--dir`, `--length`, `--ignore` |
| `env planets` | Every planet: center, radius, highest hill | |
| `env surface [<entity>]` | Altitude above the nearest planet's terrain, its material and biome | `--at` |
| `env air [<entity>]` | Air density at a character, grid or floating object | |

```powershell
se2test env gravity
se2test env ray --dir 0,-1,0 --length 500
se2test env surface --at 0,60000,0
se2test env planets
```

- Without an entity or `--at` they use the local player.
- `env ray` ignores the entity it starts from. Aim with `--point`, `--to` or `--dir`. `--length` is at most 10000
  metres. `--ignore` may be repeated.
- `env surface` measures to the terrain as generated, without digging. Terrain can only be hit by `env ray` near a
  player or grid.
- The game has no air density for a point, so `env air` needs an entity.

## Events and screenshots

| Command | What it does | Options |
|---|---|---|
| `events` | What happened so far | `--type`, `--entity`, `--since`, `--limit` |
| `events mark` | Print a mark: a position in the events | |
| `events wait` | Wait for the next event of a type | `--type`, `--entity`, `--since`, `--for` |
| `screenshot [<path>]` | Save the game view as a new .png or .jpg file | `--no-ui` |

```powershell
se2test events mark
se2test events wait --type block.destroyed --since <mark> --for 30
se2test events --type block --limit 20
se2test screenshot C:\temp\ship.png --no-ui
```

- Types: `entity.added`, `entity.removed`, `block.damaged`, `block.destroyed`, `player.seated`, `player.unseated`, or
  only `entity`, `block` or `player`.
- Event marks and log marks are different numbers.
- Damage has a buffer of its own, so an explosion can't push out other events. Each buffer keeps the newest 10,000.
- `screenshot` never overwrites a file. Without a path it makes a new file in
  `%LOCALAPPDATA%\se2-test-framework\screenshots`.

## Plugins, logs and errors

| Command | What it does | Options |
|---|---|---|
| `plugins` | Plugins the game was started with, whether they loaded, their test methods | |
| `patches` | Methods patched with Harmony, by which plugin, and where two plugins patch the same one | `--plugin`, `--conflicts`, `--dll` |
| `call <method> [name=value ...]` | Call a plugin's own `[TestRpc]` method | |
| `mark [<label>]` | Print a mark: a position in the logs | |
| `log` | Game, agent and plugin log lines | `--since`, `--lines`, `--contains`, `--source` |
| `errors` | Exceptions, failed assertions and error lines | `--since`, `--thrown` |

```powershell
se2test plugins
se2test patches --conflicts
se2test patches --dll MyPlugin.dll --dll OtherPlugin.dll --conflicts
se2test call sample.greet name=tester
se2test mark "before greet"
se2test log --since <mark> --contains hello
se2test errors --since <mark>
```

- In `call`, a value that is valid JSON (`5`, `true`) is sent as that, anything else as text.
- `--source` is `game`, `agent` or `plugin`. `--lines` defaults to 50.
- See [what counts as an error](troubleshooting.md#what-counts-as-an-error).

### Do two plugins patch the same method?

`patches` asks the running game, in the main menu too. With `--dll` (repeatable) it reads plugin files instead: no
game needed, and the plugins are never loaded. `--plugin` is part of a plugin's name. `--conflicts` shows only
conflicts, and exits with 1 if there are any. With `--dll` it also exits with 1 if a file can't be read.

A conflict is a method that two or more plugins patch. The agent's own patches are listed, but don't count.

| Severity | Meaning |
|---|---|
| `high` | A prefix returns bool, so it can skip the original and the other plugins' prefixes |
| `medium` | A transpiler rewrites the code the others were made for |
| `note` | All the patches run. Only their order can matter |

What can't be worked out is listed as `unknown`. No conflicts with unknowns left doesn't prove there are none.

- **Game:** a plugin may bring its own copy of Harmony. Every copy is read. One that can't be read is an `unknown`.
- **Files:** it understands `[HarmonyPatch]` attributes, `harmony.Patch(...)` with constant arguments, and SE2Core's
  `Feature.Prefix` and `Postfix`. `TargetMethod`, `[HarmonyPatchAll]` and names put together at run time are
  `unknown`.
- **Files:** the game's own DLLs are not read. So a patch that names no overload counts as the same method as one that
  does, a misspelled method is not noticed, and a method named through a derived class is not matched to its base class.

## Record a test

Do something once with `se2test`, the MCP tools or your own client, and get a C# test that does it again.

| Command | What it does | Options |
|---|---|---|
| `record start [name]` | Record every call the game gets from now on, whoever sends it | `--all` (also `ping` and `world state`), `--discard` |
| `record state` | Whether a recording runs, and how many calls it has | |
| `record stop` | End the recording and save it | `--out <file.json>` |
| `record save` | Save the running recording so far, or the last one again | `--out <file.json>` |
| `record export <file.json>` | Make a C# test of it. Needs no game | `--out <Test.cs>`, `--format xunit`, `--class <name>` |

```
se2test record start fly the miner
se2test spawn miner --at 0,100,0
se2test entities --type Grid
se2test record stop --out fly.json
se2test record export fly.json --out FlyTheMinerTests.cs
```

Part of the result:

```csharp
var ship = await Game.SpawnGridAsync(new SpawnParams { Blueprint = "miner", Position = new Vec3(0, 100, 0) });
Assert.Single(ship.Grids);
Assert.Equal(1, (await Game.QueryEntitiesAsync(new EntitiesQueryParams { TypeContains = "Grid" })).TotalMatched);
```

The file has a fixture, a collection and one test, and compiles in a project that references `SE2.TestFramework.Sdk`
(see `samples/SamplePlugin.Tests`). Read it before you rely on it:

- Ids change with every world load. The test uses the result an id came from, `name:...`, `player:local`, or a block's
  grid and cell or name. An id with none of these stays, with a `TODO` comment.
- There are no sleeps. Asking the same thing until it changed becomes `WaitUntilAsync`, `WaitForEventAsync` or
  `StepAsync`. Where it can't tell what you waited for, there is a `TODO` comment.
- The fixture starts the scenario you created the world from, and the test sets its mode. `world load`, `create` and
  `unload` are left out, with a comment. Local mods it was loaded with go to the fixture's `Mods` if you also ran
  `se2test mods` while recording, because only that tells their folders. Else there is a `TODO`. Start the recording
  before you create the world: a world that was open already, or a second one, is not in the test.
- A call that failed becomes `Assert.ThrowsAsync<Se2RpcException>`.
- Asserts check counts, names, switches and types, and measurements only with a tolerance. Delete the ones that don't
  matter to you.

`record start` fails if the last recording was not saved or exported. `--discard` loses it. `--out` never overwrites a
file. A recording survives world loads and ends with the game. It keeps the first 2,000
calls, up to 1 MB for one call's parameters or result and 32 MB in all, and says what it left out. It never has the
agent's token, but it does have everything else that was sent, like names and file paths.

## Test methods in a plugin

Reference `SE2.TestFramework.Extensibility` and mark static methods with `[TestRpc]`:

```csharp
[TestRpc("sample.greet", Thread = TestThread.Engine)]
private static void Greet(string name = "world") => SamplePlugin.Greet(name);
```

The name needs a dot. Any visibility works. Parameters are matched by name, and ones with a default value are
optional. `Thread` picks the game thread the method runs on:

| `TestThread` | Runs on | Use for |
|---|---|---|
| `ServerTick` (default) | Right after the server scene's tick | Entities, grids, physics. Needs a loaded world |
| `ClientTick` | Right after the client scene's tick | Local player, UI state. Needs a loaded world |
| `Engine` | The engine thread's update queue | Anything that also works in the main menu. Don't touch entities |
| `Any` | A thread-pool thread | The plugin's own thread-safe state only |

Return and accept plain data (numbers, strings, records, lists), not game objects. Code after an `await` in a test
method no longer runs on the game thread, so do the game work before the first `await`.

## Test SDK options

`Se2GameOptions`, returned from your fixture's `Options`:

| Property | Meaning |
|---|---|
| `Plugins` | Plugin DLLs under test |
| `Mods` | Folders of content mods under test. The world is loaded with them. See [Mods](#mods) |
| `SkipLint` | `true` starts also with a mod that has lint errors or is not built |
| `Scenario` | World to start in (default `EmptyWorld`). It is a throwaway and is never saved |
| `AgentDir` | Folder of the agent, if it is not found by itself |
| `Direct` | `true` starts the game with arguments, also when the loader is set up. Steam asks to accept them |
| `StartTimeout` | How long the start may take (default 5 minutes) |
| `KeepOpen` | `true` leaves the game open after the tests. The next run needs it closed |

Members of `Se2Test` you can override:

| Member | Meaning |
|---|---|
| `IsExpected(ErrorEntry)` | Return true to accept an error a test causes on purpose |
| `FailOnErrors` | `false` writes errors to the output without failing the test |
| `FailOnThrown` | `true` also fails on exceptions that passed through a tested plugin, even if it caught them |

In a test, `Game` is the typed client (`Se2Client`).

## JSON-RPC methods

The agent serves JSON-RPC 2.0 on `http://127.0.0.1:27080/rpc` (the next ports if that one is taken), with a random
bearer token. Port and token are in `agent.json`.

| Area | Methods |
|---|---|
| Status | `agent.ping` |
| Worlds | `world.state`, `world.list`, `world.load`, `world.create`, `world.mode`, `world.unload`, `mods.list`, `mods.check` |
| Simulation | `sim.state`, `sim.pause`, `sim.resume`, `sim.step`, `wait.until` |
| Entities | `entities.query`, `entities.get`, `entities.delete` |
| Player | `player.get`, `player.teleport`, `player.sit`, `player.stand`, `player.respawn` |
| Character | `character.get`, `character.set`, `character.kill`, `character.jetpack` |
| Grids | `blueprints.list`, `blueprints.create`, `grids.spawn`, `grids.create`, `grids.power`, `grids.velocity`, `grids.static` |
| Blocks | `blocks.list`, `blocks.get`, `blocks.set`, `blocks.types`, `blocks.place`, `blocks.remove`, `blocks.damage`, `blocks.repair` |
| Inventory | `items.types`, `inventory.get`, `inventory.add`, `inventory.remove`, `inventory.move` |
| Ships | `ship.state`, `ship.control`, `ship.stop`, `ship.dampeners` |
| Environment | `env.gravity`, `env.raycast`, `env.planets`, `env.surface`, `env.air` |
| Events | `events.mark`, `events.read`, `events.wait`, `screenshot` |
| Plugins and logs | `plugins.list`, `plugins.patches`, `log.mark`, `log.read`, `errors.since`, and each plugin's own `[TestRpc]` methods |
| Recording | `record.start`, `record.stop`, `record.state`, `record.get` |

Single player runs a client and a server session in one process. Simulation state (movement, grids, power) is read
from the server session. Visuals and input go through the client session.

A request can have a `"world"` next to `"params"`: the `worldId` from `world.state`. The agent then refuses the call with
`-32007` when another world is open, or that one is not the agent's any more. It looks right before the work, on the
game's own thread. Every load of a world has another id. In C#: `client.InWorld(id)`.

## Projects

| Project | What it is |
|---|---|
| `src/SE2.TestFramework.Agent` | In-game plugin, loaded with the game's `-plugins:` argument. Built on Keen's `SE2Core`, which helps its Harmony hooks survive game updates |
| `src/SE2.TestFramework.Loader` | Tiny plugin for Steam's Launch Options, for `se2test setup`. Loads the agent when a launch asks for it |
| `src/SE2.TestFramework.Protocol` | JSON-RPC messages, method names, endpoint file. No game references |
| `src/SE2.TestFramework.Client` | Typed async client, one method per JSON-RPC method |
| `src/SE2.TestFramework.Cli` | `se2test` |
| `src/SE2.TestFramework.Inspect` | Reads plugin DLLs without the game, for `patches --dll`. No game references |
| `src/SE2.TestFramework.Export` | Turns a recording into a C# test, for `record export`. No game references |
| `src/SE2.TestFramework.Extensibility` | `[TestRpc]` and `TestThread`, for a plugin under test. No game references |
| `src/SE2.TestFramework.Sdk` | xUnit helpers: `Se2Game`, `Se2GameFixture`, `Se2Test`. Starts the game |
| `src/SE2.TestFramework.Mods` | Tests content mods: `mod lint`, `launch --mod`, `mod check`. Reads the game's files, no game references |
| `src/SE2.TestFramework.Mcp` | `se2test-mcp`, an MCP server for Claude or any MCP client. See [MCP server](mcp.md) |
| `tests/SE2.TestFramework.Protocol.Tests` | Offline tests: protocol, client, RPC server |
| `samples/` | `SamplePlugin` and `SampleMod`, each with tests, and `SampleMod.Build`, in their own `Samples.sln`, because running the tests starts the game |
