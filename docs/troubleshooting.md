# Troubleshooting

Back to the [README](../README.md). Commands: [CLI reference](cli.md), [MCP server](mcp.md).

## Starting the game

- **Nothing happens after `launch`.** Steam asks you to accept the custom launch arguments. The game does not start
  until someone at the PC accepts. `launch --wait` and the test fixture time out if nobody does. The
  [one-time setup](../README.md#one-time-setup) stops the question.
- **"The game started, but the loader did not answer."** Its line is not in Steam's Launch Options, or was changed. Paste
  the line from the message, with its quotes, close the game and launch again.
- **"Steam did not start the game in 2 minutes."** Look at Steam: it may be updating the game, syncing saves, or asking
  something. When the game runs, close it and launch again.
- **"The game started without the agent."** The message says why, and so does
  `%LOCALAPPDATA%\se2-test-framework\loader\loader.log`. After an update of this repo, run `se2test setup` again.
- **"The agent can't keep its worlds from autosaving", or the reports to Keen are not off.** The agent loads no world in
  this game, so nothing can be saved. A game update may have changed something. Close the game.
- **"The game took the request and closed while loading plugins."** A plugin crashed the game. See `loader\loader.log` and the
  game's newest [log](#logs).
- **"Another launch already waits for Steam".** Stop the other `se2test launch`, test run or MCP launch, or wait for it.
- **After a game update, the game crashes at start, also when you play.** Delete the loader's line in Steam's Launch Options.
  Put it back once se2test is updated.
- **"The loader can't be replaced."** The game is running and locks it. Close it and run `se2test setup` again.
- **The game shows a message about its plugin path and closes.** The line is still in Steam's Launch Options, but the loader is
  gone. Delete the line, or run `se2test setup`.
- **`launch --direct` runs, but the agent never answers.** With the loader's line in Steam the game gets two `-plugins:`
  arguments, and the loader adds what the game leaves out. If it didn't, `loader\loader.log` may say why. Run
  `se2test setup` again, or take the line out of Steam meanwhile.
- **The game starts twice.** This is normal. The first copy exits after about a second so that Steam can start the
  real one.
- **"Space Engineers 2 is running and has the deployed DLL locked."** Close the game. `launch` and the tests start
  their own copy.
- **The agent never answers.** If a plugin under test throws in its constructor, the game closes before the agent is
  up. Look in the newest [logs](#logs), and search the game log for `Plugin NOT loaded`.
- **"Cannot find src\SE2.TestFramework.Agent\run-game.ps1".** Run from the repo, or see
  [launch](cli.md#launch-and-status) for `--agent-dir` and `SE2TEST_AGENT_DIR`.
- **The samples don't build: "Space Engineers 2 not found".** Build `src\SE2.TestFramework.Agent` first. It finds the
  game and remembers the folder.

## Closing the game

- **The game logs a "crash" with exit code -1 when it shuts down.** This is harmless. The game flags Harmony
  (`0Harmony.dll`). No dump is written.
- **The game closes when the tests end.** The xUnit fixture does that, without saving. Set `KeepOpen = true` in
  `Se2GameOptions` to keep it open. Close it yourself before the next run.
- **Reports to Keen.** SE2 uploads its recent logs to Keen on exit whenever a warning was logged, and any Harmony plugin
  logs one. So `launch` and the tests pass the game's `-forceDisableCrashReporting`, or the loader makes the same setting. In a live run with it, no crash
  reporter started. `launch --crash-reports` turns reporting back on.

## Command line

- **`se2test` is not found.** `%USERPROFILE%\.dotnet\tools` must be on PATH. The .NET SDK normally sets that up. Open a
  new terminal after installing.
- **A CLI change has no effect.** Run `tools\install-cli.ps1` again. If PowerShell blocks the script, use
  `tools\install-cli.cmd`.
- **PowerShell splits `--at 1,2,3` into three arguments.** The CLI accepts that, so no quotes are needed.
- **A selector stops working after a reload.** Entity ids change every time a world loads. Use `name:"..."` or
  `player:local`.
- **`-32001 no world loaded`.** The command needs a world. `ping`, `blueprints` and `world` work in the main menu.
- **`-32002`.** The command's game feature is off, because this game build lacks something it needs. `se2test ping`
  lists the features.
- **`-32007`.** The call was meant for one world (`mod check` does that), and the player has opened another one. Nothing
  was done.
- **`wait` never succeeds.** Conditions are checked after server ticks, so a paused game never meets them.
- **`ship move` does nothing.** It needs working thrusters, power and fuel, and a grid that is not static. Locked landing
  gear turns thrust off.

## What counts as an error

- A game log entry that is an exception, a failed assertion (`Assertion Failure: ...`) or has severity Error or
  Critical fails a test (`Se2Test`).
- An exception thrown while a tested plugin was on the stack, but caught, does not fail a test by default.
  `se2test errors --thrown` and `FailOnThrown` include it.
- A plugin's own log file is only followed if the plugin uses `SE2Core.Log` (the PrototypeEngineers core). Other
  private log files are not seen.
- Log lines written before the agent starts, about 2 seconds into the game, are not captured.
- If the agent cannot watch the log, the check fails the test with its warning instead of reporting no errors.

## Logs

| What | Where |
|---|---|
| Agent log | `%APPDATA%\SpaceEngineers2\TestAgent\` |
| Game log | `%APPDATA%\SpaceEngineers2\Temp\Logs\` |
| Agent port and token | `%LOCALAPPDATA%\se2-test-framework\agent.json` |
| Saves | `%APPDATA%\SpaceEngineers2\AppData\SaveGames` |
| Blueprints | `%APPDATA%\SpaceEngineers2\AppData\Blueprints` |

While the game runs, `se2test log` and `se2test errors` read the log through the agent.

## MCP server

- **The `se2` server is not listed, or fails to start.** The repo's `.mcp.json` starts it with `dotnet run`, so a build
  error stops it. Run `dotnet build src\SE2.TestFramework.Mcp` to see the error. Or use the installed tool:
  `tools\install-mcp.ps1`, then `claude mcp add se2 -- se2test-mcp`. Claude Code also asks you to approve a server
  from `.mcp.json` before it starts.
- **The first start is slow.** `dotnet run` builds the server first. Later starts are quick. The installed tool does
  not build.
- **`game_launch` cannot find the agent.** Outside this repo, set `SE2TEST_AGENT_DIR` to the folder
  `src\SE2.TestFramework.Agent`, in a new terminal. `tools\install-mcp.ps1` prints the path.
- **A server change has no effect.** Run `tools\install-mcp.ps1` again, with every client of the server closed.
