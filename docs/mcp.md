# MCP server

Back to the [README](../README.md). Same commands from a shell: [CLI reference](cli.md).

The refusals in a world the player opened have only been tested offline.

## What it is

`se2test-mcp` is an MCP server over stdio. Claude, or any MCP client, can use it to drive Space Engineers 2: start
the game with your plugin, load a throwaway world, spawn and fly ships, change blocks, and read the game's errors.
It talks to the same in-game agent as `se2test`. It has 48 tools. Options:

- `--endpoint <file>`: the agent's endpoint file, when it is not the default one.
- `--allow-own-world`: let tools change a world you opened yourself. Off by default, see
  [What it won't do](#what-it-wont-do). Add it in your MCP configuration: `"--", "--allow-own-world"` at the end of
  `args` in `.mcp.json`, or `claude mcp add se2 -- se2test-mcp --allow-own-world`.

## Setup

- **In this repo:** open the repo in Claude Code. It offers the `se2` server from `.mcp.json` and asks you to
  approve it. The server starts with `dotnet run`, so the first start builds it.
- **Installed tool:** run `tools\install-mcp.ps1` (or `tools\install-mcp.cmd`). Then, in a new terminal in your
  project's folder, run `claude mcp add se2 -- se2test-mcp`. Run the installer again after changing the server.
- **Outside this repo:** `game_launch` needs `SE2TEST_AGENT_DIR` set to the folder `src\SE2.TestFramework.Agent`.

- **Steam's prompt:** with the [one-time setup](../README.md#one-time-setup), `game_launch` starts the game without it. If
  the setup's line is missing in Steam, `game_launch` says so. `direct` starts with arguments and the prompt.

Problems: [troubleshooting](troubleshooting.md#mcp-server).

## Tools

| Group | Tools |
|---|---|
| Game | `game_status` (start here), `game_launch`, `game_close`, `screenshot` |
| Worlds and time | `catalog` (saves, scenarios, blueprints, mods, block and item types), `world_load`, `world_mode`, `world_unload`, `sim` (state, pause, resume, step) |
| Entities | `entities_query`, `entity_get`, `wait_until`, `grid_spawn`, `grid_delete`, `blueprint_create` |
| Player and character | `player_get`, `player_teleport`, `player_seat`, `player_respawn`, `character_get`, `character_set`, `character_kill` |
| Blocks | `blocks_list`, `block_get`, `block_set`, `block_place`, `block_remove`, `block_health` (damage or repair) |
| Inventory | `inventory_get`, `inventory_change` (add, remove, move) |
| Ships | `ship_get`, `ship_control`, `ship_stop`, `grid_velocity`, `grid_switch` (power, dampeners, static) |
| Environment | `env_get` (gravity, surface, air, planets), `env_ray` |
| Logs and plugins | `mark`, `errors_get`, `log_read`, `events_read`, `events_wait`, `plugins_list`, `plugin_patches` (which plugins patch the same game method), `plugin_call` |
| Recording | `record` (state, start, stop; start keeps a recording you did not export, unless `discard`), `record_export` (the recording as a C# test, returned or written to a new file) |
| Mods | `mod_check` (every block and item of a content mod in a throwaway world) |

Each tool describes its own parameters. Entities are named by selector (`id:45:1`, `name:Blue Ship`,
`player:local`), points are text like `0,100,0`.

## What it won't do

- **It doesn't change a world you opened yourself.** There, or when the game doesn't say whose world is open, every
  tool that changes something is refused (grids, blocks, inventories, ships, player, character, `plugin_call`).
  Reading, waiting, `sim`, `mark`, `screenshot` and `blueprint_create` still work. Only you can switch this off, with
  `--allow-own-world`.
- **Not protected:** a save that was loaded with `world_load` or `game_launch`. It counts as the agent's. Tools can
  change it, and `world_unload` and `game_close` lose its unsaved progress. Use scenarios for tests.
- It never uses `force` on your own world: `world_unload` and `world_mode` refuse there, also with
  `--allow-own-world`. It tells you the `se2test` command to run instead.
- It never saves. Worlds it starts do not autosave.
- `game_close` only closes a game this server started, and not while you have your own world open. It only kills a
  game that doesn't close when the open world is the agent's, or there is none.
- `game_launch` is refused while the game runs, for a scenario or save that doesn't exist, and for a content mod the game
  would not load. If the game comes up after the timeout (Steam was slow, or its prompt was accepted late), the world with the mods is still loaded, or
  `game_status` says which call to make. `mod_check` never runs in your own world, also with `--allow-own-world`.
- `plugin_call` only calls a plugin's own `[TestRpc]` methods, not the framework's built-in ones.
- It does not start the game on its own: the instructions tell the model to ask first, and without the
  one-time setup someone at the PC has to accept Steam's launch prompt.

## Example test loop

1. Build your plugin with `dotnet build`.
2. `game_launch` with `plugins` set to the full path of the plugin DLL. Wait for it. If your MCP client gives up on the
   call first, the launch goes on: ask `game_status` until `launching` is gone.
3. `plugins_list` to see that it loaded and which methods it has.
4. `mark`, then `plugin_call` and any game tools the test needs (`grid_spawn`, `ship_control`, ...).
5. `errors_get` and `events_read` with the marks from step 4.
6. `game_close`, change the code, and repeat from step 1.

For a content mod: `game_launch` with `mods` set to the full path of the mod's folder, then `mod_check` with the same folder.
