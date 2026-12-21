# SE2.TestFramework.Agent

In-game plugin for the SE2 Test Framework. Loaded with
`SpaceEngineers2.exe "-plugins:<path>\SE2.TestFramework.Agent.dll"`, it serves localhost JSON-RPC
so tests, the `se2test` CLI and (later) an MCP adapter can drive a running client.

Scaffolded with Keen's PrototypeEngineers skill (`new-prototype.ps1`), then renamed into this
solution layout.

## Before you run it

A plugin is code that runs inside Space Engineers 2 with the same access to your PC as any
program you start. Only run builds you trust, and back up saves you care about.

## What it does

- Once the engine is up it listens on `http://127.0.0.1:27080/rpc` (next ports if taken) with a
  random bearer token, and writes `{port, token, pid, gameVersion}` to
  `%LOCALAPPDATA%\se2-test-framework\agent.json`.
- Methods (each is its own SE2Core feature, so a game update disables only what broke):
  - `agent.ping` - agent/game version, world loaded, sessions, feature ON/OFF states.
  - `entities.query {typeContains?, near?, radius?, limit, includeComponents?, includeChildren?}` -
    top-level world entities from the server session, read on the server scene's thread.
  - `player.teleport {position, orientation?}` - moves what the local player controls, the same
    way the game's own debug teleport does (`EntityAdmin.TeleportEntity`).
- World-bound methods answer error `-32001` (no world loaded) in the main menu.

## Layout

- `AgentPlugin.cs` - entry point: tiny constructor, then feature install, RPC start and a 1 Hz
  engine-thread tick once `VRageCore` exists.
- `RpcServer.cs` - plain .NET HttpListener JSON-RPC server (also compiled into the tests).
- `Game\` - the only folder that touches the game: `Sessions`, `Dispatch` (engine-thread and
  server-tick marshalling), `Hooks` (features + `Scene.Tick` postfix), `AgentMethods`.
- `SE2Core\` - vendored from the skill; don't edit. `SE2Core\Sessions.cs` is excluded from the
  build: `Game\Sessions.cs` replaces it, because the agent also needs to know which load of a world is open.

## Build, deploy, launch

`run-game.ps1` (or `se2test launch`) builds, copies to `bin\Deploy` and starts the Steam game with
the plugin. `-NoLaunch` only deploys and prints the Steam Launch Options line.

## Logs

- Plugin: `%APPDATA%\SpaceEngineers2\TestAgent\`
- Game: `%APPDATA%\SpaceEngineers2\Temp\Logs\` (search for "Plugin NOT loaded" if nothing happens)

## Third-party

Uses [Harmony](https://github.com/pardeike/Harmony) (`0Harmony.dll`), MIT licence - see
`tools\0Harmony-LICENSE.txt`.
