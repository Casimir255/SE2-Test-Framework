# Working on the framework

Conventions, and what was learned about the game. Users only need the [README](../README.md) and the [CLI reference](cli.md).

## Parts

- **Agent** (`src/SE2.TestFramework.Agent`): the plugin inside the game. It serves JSON-RPC on 127.0.0.1 with a token, and
  runs each call on the right game thread.
- **Client** and **Protocol**: the typed client, `GameLauncher`, and the shared wire types.
- **Cli** (`se2test`), **Mcp** (`se2test-mcp`), **Sdk** (xUnit fixture and base class): all use the client.
- **Extensibility**: the `[TestRpc]` attribute. **Loader**: see below. **Mods**, **Export**: mod checks, recording to test.
- `samples/` has its own solution, because running its tests starts the game.

## Checks before a commit

```powershell
dotnet build SE2.TestFramework.sln
dotnet test SE2.TestFramework.sln
powershell -NoProfile -ExecutionPolicy Bypass -File "$env:USERPROFILE\.claude\skills\prototype-engineers\scripts\compat-check.ps1" -Project "$PWD\src\SE2.TestFramework.Agent"
```

The last one is from Keen's PrototypeEngineers skill. It checks every feature against the installed game without starting it.
Then try the change in the game, in a throwaway world: some mistakes only show there.

## Conventions

- Only `src/SE2.TestFramework.Agent/Game/` may use game types (the build enforces it).
- One RPC method = one constant in `Protocol/Methods.cs` = one `Feature` in `Game/Hooks.cs` = one handler
  in `Game/AgentMethods.*.cs` through `Guarded(Hooks.X, ...)` = one method in `Client/Se2Client.cs` =
  one CLI command.
- Server entities only inside `Dispatch.OnServerTick`, client ones inside `Dispatch.OnClientTick`,
  engine work in `Dispatch.OnEngine`. Look components up with `World.Find<T>(entity)`.
- Errors: `throw new RpcException(ErrorCodes.X, "what to do about it")`.
- Never edit `SE2Core/`. No `async void`. Checked against game build 4.1.1.97: decompile, don't guess.
- Offline tests live in `tests/SE2.TestFramework.Protocol.Tests` and never start the game.

## Inventory (server tick, decompiled from 4.1.1.97)

- `Keen.Game2.Simulation.WorldObjects.Items.InventoryComponent`. Get them with
  `entity.All<InventoryComponent>()` (or scan `entity.Components`), never `TryGet`: it asserts. Blocks and
  characters keep them on their own entity (`EntityAdmin.SpawnItemIntoInventory` does the same for any
  target entity; for characters this still needs a live check).
- Read: `ReadOnlySpan<ItemStack> Items`, `(FixedPoint Max, FixedPoint Current) Mass`,
  `FixedPoint GetFillRatio()`, `FixedPoint CountItem(ItemDefinition)`, `int InventoryIndex`. No volume.
- Add: `FixedPoint AddItemByDef(ItemDefinition def, int? itemIdx, FixedPoint amount, bool allowPartial = true)`
  returns what was added (0 when filtered out or full).
- Remove: `ItemStack RemoveItemByDef(ItemDefinition def, FixedPoint? amount)`, `void RemoveAllItems()`.
- Move: don't use `TransferByDef` or `TransferByDefAsync`: they remove items before checking stack slots, so items
  are lost when the target is full. Don't use `RemoveItemByDef` either: it skips stacks with other metadata. Plan first,
  then `RemoveItemByIndex` + `AddItemByDef`. Conveyors: `InventorySystemComponent.AreConnectedAsync`.
- Characters: five inventories on the character entity itself (main, consumables, schematics, datapads, quest).
- Production blocks (`ItemConverterComponent`): fields `InputInventory` and `OutputInventory`.
- Item ids: `def.Guid`, `def.DebugNameShort` (file name, stable, readable), `def.DisplayName.EvaluateText()`.
  Catalogue: `Singleton<DefinitionManager>.Instance.GetDefinitionsOfTypeAndDescendants<ItemDefinition>()`.

## Blocks (server tick, decompiled from 4.1.1.97)

- Enumerate: `grid.VisitAllBlocksWithComponent<CubeBlockComponent>(Action<T> visitor, bool includeSubgrids = true)`;
  the block entity is `block.Entity`.
- `CubeBlockComponent`: `Definition`, `GetFirstOccupiedCell()` (Vector3I), `BlockOrientation`, `AABB`,
  `float HealthIntegrity` (fraction 0..1), `float BuildProgress`, `bool IsDestroyed`.
  `Definition.MaxHealth` is the absolute maximum.
- Type name: `Definition.LocalizableBlockTypeDisplayName.ToString()`; stable ids `Definition.Guid`,
  `Definition.DebugNameShort`.
- `FunctionalBlockComponent` (not on every block): `LocalizableText DisplayName {get;set;}`, `bool Functional`,
  `bool Working`. A string converts to `LocalizableText` implicitly; `ToString()` goes back.
- On/off: `PowerableBlockComponent : FunctionalBlockComponent`, `bool Enabled {get;set;}`, `bool Supplied`.
  Whole grid: `CubeGridComponent.GridIsTurnedOn`, `SetGridPower(bool)`.
- Settings: no terminal attribute exists. Decision: expose the public get/set properties of simple types
  (bool, number, enum, string, LocalizableText, FixedPoint) on the block's own components by reflection, as
  `Component.Property`.
- Power and gas: `((IResourceNode)component).GetResources(BufferReference<ResourceNodeData>)` gives
  `Resource, Current, CurrentMax, TheoreticalMax, IsConsumer`. Batteries and tanks:
  `ResourceContainerComponent` `CurrentChargeValue`, `MaxChargeValue`, `CurrentChargeLevel` (0..1),
  `CurrentChargeFlowRate`, `ResourceType`, `Mode` (Auto, Charge, Discharge). Grid totals:
  `ResourceDistributorComponent.TryGetResourceStats(StringId)` -> `AvailableResources`, `ConsumedResources`.

## Build and damage (server tick, decompiled from 4.1.1.97)

- Damage: `CubeBlockComponent.DealDamage(new BlockDamageInfo(float absoluteDamage))`, damage >= 0. Below the
  definition's `DestructionThreshold` the game destroys the block itself.
- Repair: `CubeBlockComponent.ChangeBuildProgress(float ratio)` raises health first; checks no items.
- Remove: `CubeGridComponent.RemoveBlock(CubeBlockComponent)`.
- Place: follow block undo, `AddRemoveBlocksBase.SpawnBlocks` (~149-250): bundle root(s) get a world
  `WorldTransformComponentObjectBuilder.Transform`, `BundleInitArgs { Bundle, AllSpawnedEntities, EntityParents }`
  with the grid entity as parent, then `session.Get<IEntitySpawner>().SpawnBundle(...)`. Block template:
  `DefaultPrefabsPostProcessor.GetDefaultOBFor(definition)` (throws KeyNotFoundException if there is none).
  Cell to local: `CubeGridCoords.GridToLocal(Vector3I)`. World = `grid.WorldTransform * relative`.
- Corrections from building it: `DefaultPrefabs` is keyed by `EntityCompositeDefinition` (block definition via
  `composite.TryGetDefinition`). Block position is a grid-relative `ChildTransform`, parent via `EntityParents`; no world
  transform. A static grid touching no terrain can turn dynamic by itself.
- Velocity: `grid.Data.GetWritePtr<RigidBodyData>()` `LinearVelocity`, `AngularVelocity` (world, rad/s).
  `GridPhysicsComponent`: `GridMotionType` (Static/Dynamic), `SetGridMotion(bool isStatic)`, `SetAlwaysActive(bool)`.
  No public force or impulse method.

## Ship control (server tick, decompiled from 4.1.1.97)

- No pilot needed: write the grid entity's own data. `ControlData { Vector3 Movement, Rotation }`
  (grid-local, -1..1, forward is -Z, up +Y, right +X) and `AngularControlData { Vector3 TargetAngularVelocity }`
  (grid-local rad/s; X pitch, Y yaw, Z roll; used only while there is no `TargetControlData`).
  All in `Keen.Game2.Simulation.WorldObjects.Movement`.
- With somebody in a seat, `CockpitInputHandlerComponent` on that player's client sets both on the grid whenever the
  input changes, and they sync to the server. Every seat has one, passenger seats too. Refuse direct control then.
- Nothing resets directly written data: hold it for N ticks, then set both to default.
- Thrust runs only on a Dynamic grid with working thrusters (`NeedsUpdateThrust`, `ThrustEnabled` are set by
  the game). A sleeping grid may need `GridPhysicsComponent.SetAlwaysActive(true)` while controlled (live check).
- Dampeners: `EntityMovementExtensions.ToggleDampeners(this in DEntityContext data, bool clearRelativeDampeners = true)`,
  `GetDampenerState(...)` (Off, Absolute, Relative). `DampeningData` present = on.
- Seats: "use" runs on the CLIENT scene: `CockpitControllableComponent.TryPilotAsync` and `TryUnpilotAsync`.
- Raw signs: +Y turns left and +Z rolls left (the API flips them). Axes are the grid's, not the cockpit's.
- `ConnectedToStaticEntity` (landing gear) disables thrust. `SeatComponent.Pilot` is who sits in a seat; the grid itself
  doesn't know its pilot.
- Sitting in a world the agent did not load can trigger the game's cockpit autosave.

## Character state (server tick, decompiled from 4.1.1.97)

- `Keen.Game2.Simulation.WorldObjects.Characters.CharacterLifeComponent`: `float Health` (read-only), `MaxHealth`,
  `bool IsAlive`, `Heal(float)`, `DoDamage(float, DamageSourceDefinition, LocalizableText? = null, bool ignoreCreative = false)`.
- Kill: `RequestDeath()` (the game's own respawn key path; works in creative). Dead = `!IsAlive`.
- Stats: `Keen.Game2.Simulation.WorldObjects.Characters.Stats.StatCollectionComponent`: `StatData GetStat(StatDefinition)` (`TryGetStat` is null for stats that never changed)
  (`Value`, `MaxValue`), `bool TrySetValue(StatDefinition, float, bool ignoreCreative = false)` (clamps; false in creative
  unless `ignoreCreative`; refuses decreases on locked stats).
- Stat definitions by GUID: Energy 675206d7-7a7a-445c-946c-e0a74bbcd862, Oxygen c162f32f-75ab-4d17-8a49-696dc6caf1ff,
  Hydrogen fec470a5-43de-4c0d-a712-1bcffd731373 (both 0..100; Energy max is 342), Health 3a40976e-7f57-46ea-a1a3-4d8124722e04.
- Jetpack: `CharacterMovementComponent.RequestStateToggleInternal()` (server) toggles; `CurrentMovementState` reads it.
- Respawn: the client does it by itself after a death (3 s death screen, spawn, possess), and only waits for a click when
  a home point or another player's point exists. Don't call `RespawnSessionComponent.Respawn`: it leaves two characters.

## World setup (decompiled from 4.1.1.97)

- Corrections from building it: a player in `CreativeOwners` stays creative after `CreativeGlobal = false`, so survival clears
  those too. Create takes a mod list as well (`WorldLoadArgs.OverrideModList`, replaces the world's own). Local mods come from
  `Temp\LocalMods\ModIndex`, read once at game start. Loading a Workshop mod makes the game itself call
  `SteamUGC.DownloadItem`, even when it is installed; our code never downloads or subscribes.
- The New Game screen has no mode setting: each button loads a ready-made scenario save
  (`MainMenuComponent.StartScenario(WorldSaveId, string? overrideName = null)`: creative = `ScenarioSaveRedShip`,
  survival = `ScenarioSaveSurvival`).
- Mode at runtime: `GameModeSessionComponent : IGameMode` (`Keen.Game2.Simulation.GameSystems.Player`), `IsCreative(...)`,
  `IsInvulnerable(...)`.
- Set the mode: `GameModeSessionComponent.CreativeGlobal {get;set;}` (whole world) and `HashSet<IdentityId> CreativeOwners`
  (per player), on the server session; both sync and are saved with the world.
- Mods: `Keen.VRage.Core.Worlds.ModList`, `ModRecord[] Records` (`Project`, `Version`, `DisplayName`).
  `MainMenuComponent.LoadGame(ContainerId, BackupId?, ModList?)` takes an override list.

## Environment (server tick, decompiled from 4.1.1.97)

- Corrections from building it: `GetGravityAtPoint` only sums generators its probe is already inside, so env.gravity does its
  own range test. Air density at a point is private: `AirData` on characters, grids and floating objects only. Terrain
  collision exists only near players and grids. Surface height is generated terrain (no digging, no water).
- Gravity: `Keen.VRage.Core.Game.GameSystems.Gravity.IGravitySystem.GetGravityAtPoint(DEntity closestProbe, Vector3D)` ->
  `GravityEffectData.GravitySum` (Vector3).
- Raycast: `Keen.VRage.Physics.IPhysics.CastRay(BufferReference<SweepQueryHit>, in RayCastArgs, CollisionPreset)`,
  `RayCastArgs.CreateFromTo(from, to)` (`IgnoredEntities`), `CollisionPreset.Closest`. Hit: `Position`, `Normal`, `Fraction`,
  `DEntity Body`, `SubCollider`, `MaterialId`. Entity from body: `Entity.TryGetFromDataEntity(new DEntityContext(scene, body))`.
- Planets: `Keen.VRage.Voxels.Components.VoxelPlanetComponent`: `Name`, `Radius`, `Id`,
  `RadiusWithMaxHills` (highest hill), `AtmosphereRadius` (despite its name, radius and lowest hill), `ZeroGroundRadius`,
  `QuerySurfacePosition(Vector3 localPos, out Vector3 surface, int lod = 0, bool pinned = true)`,
  `QueryVoxelMaterial(...)`. No asteroid component and no density-at-a-point call were found.
- Air at the character: `AirData { float Density; StringId Resource }` entity data.
- Open, settle while building: getting `IGravitySystem` and `IPhysics` from a session, the probe to pass, hit to block
  (hit position to cell), planet center and world-to-local, whether the server scene has the planet component.

## Events and screenshot (decompiled from 4.1.1.97)

- Entities: `Keen.VRage.Core.Game.Systems.Session`: `Event<Entity> OnEntityAddedToScene`, `OnEntityRemovedFromScene` (its doc
  says not to register long term); entry points `AddEntityToScene`, `AddEntityBundleToScene`, `RemoveEntityFromScene`.
- Block damage: postfix `CubeBlockComponent.DealDamage(BlockDamageInfo)`. Destroyed: postfix
  `CubeBlockDestroyer.Destroy(CubeBlockComponent, BlockDamageInfo? = null, bool spawnFractures = true)` (server).
- Seats: `SeatComponent.SetPilotInternal(Entity pilot)`, `UnsetPilotInternal()` (protected virtual, server).
- Every add goes through `Session.AddEntityBundleToScene(ReadOnlySpan<Entity>)`; removes through
  `Session.RemoveEntityFromScene(Entity)` (its `DEntity` overload only marks the entity; deferred path not traced).
- Breakable blocks do reach `CubeBlockDestroyer.Destroy` (via `OnSetIntegritySignal`). Exploding blocks call it twice.
- `RemoveEntityFromScene(Entity)` runs per child and again on close: check that the entity is still in the scene.
- Screenshot: ends in the internal `ScreenshotsManager.RequestScreenshot(FileHandleWritable, TaskCompletionSource, Vector2I?
  downsample, Rectangle? crop, bool withoutUi, bool awaitWrite)` (VRage.Render12): caller picks the file, saving is async.
  Public route: `clientSession.Get<RenderContracts>().GetMainTarget().TakeScreenshotAsync(file, downsample, viewport,
  withoutUi, awaitWrite)`. The game writes only inside its own folders, so save to its temp folder, then move.
- Mod override: `LoadGame(..., ModList?)` of `MainMenuComponent` and of `SessionInGameUISessionComponent` (the in-game menu)
  sets `OverrideModList`, which wins over the world's own list. Known mods: `IUGCService.ListMods(bool onlySubscribed = true)`.
- Workshop blueprints: same `IBlueprints` as local ones. `EnumerateAllAsync(UGCEnumerationFlags, bool forceRefresh)` lists local
  and subscribed; `TryLoadAsync(BlueprintId, object lifetime)` downloads when the id has a `UGCItemId`. Never subscribe or
  unsubscribe for the user.

## Content mods

User docs: `docs/cli.md`, "Mods". Code: `src/SE2.TestFramework.Mods` (`ModLint`, `ModLaunch`, `ModCheck`), agent
`ModDefinitions.cs`, `Building.NewGrid.cs`, `ModDirs.cs`. From decompiling 4.1.1.97:

- Local mods: `-globalProjectDirs:<dir>;<dir>` adds search folders (`GameApp.TryGetGlobalProjectDirs`, `LocalProjectLocator`).
  The locator wants `<dir>\<name>\<name>.vrgproj`, and the first project with the id wins. So ModIndex is never written.
- `-start:` and `-startContent:` can't name mods. With mods the game starts into the menu, and the agent loads the world
  (`WorldLoadArgs.OverrideModList`). `Worlds.WaitForMenuAsync` first waits for the menu, plus 5 s.
- A new grid without a blueprint: `Keen.Game2.Simulation.Utils.GridBuilder`.
- A definition with a property its type doesn't have throws (`SerializationContextDefaults`). `mod lint` doesn't look into
  the object builders of a prefab (`_entity`), so it misses those.
- Seen in the game: the argument survives Steam's relaunch, and one bad definition stops the whole world from loading (an unknown
  property, or a component without its object builder, such as `BlockDecalReceiverComponent`). `mod lint` finds the first, not the second.
- The copy of the game that hands over to Steam also brings up the engine. The agent serves only once the main loop has run.
- `Session.IsEntityInScene` throws for a destroyed entity: use `World.InScene`.
- Ownership of worlds (`WorldOwnership`, `Worlds`): `GameCoreScene.GameServer` is a new entity for each load. On the core
  scene's DCS the agent looks that the menu is up and that `GameAppComponent._isTransitioning` is not set, calls
  `LoadGameAsync`, and claims the first world entity that is added while it runs (`GameCoreScene.OnEntityAdded`): nothing
  else can load meanwhile. Unloading looks at the owner and calls `Disconnect` in one go there too. After a failed load the
  task of `LoadGameAsync` is only cancelled. The reason is in the game log ("Loading of save '...' ended with exception.").
- The "world" of a request is checked in `RpcServer` and again in every `Dispatch` job. Work that doesn't go through
  `Dispatch` has to call `Worlds.Demand` itself.
- Where a definition is from: `ContentCache.TryGetProjectIdentifier` (projects are mounted under their id). Whether an
  override was applied: its GUID is in `PriorityOverrides` or `PartialDefinitions` of the definition it changes
  (`DefinitionSetManagerEngineComponent.GetDefinitionLocator`).

## MCP server

`src/SE2.TestFramework.Mcp`, command `se2test-mcp`. User docs: `docs/mcp.md`. 
- One tool class per group in `Tools/` (`GameTools`, `WorldTools`, `EntityTools`, `PlayerTools`, `BlockTools`,
  `InventoryTools`, `ShipTools`, `EnvironmentTools`, `LogTools`). `ToolCatalog.Create` lists them. A tool is a public
  method with `[McpServerTool(Name = ...)]` and a short `[Description]`.
- Tools call `Se2Client`. They never use game types.
- Errors: throw `ToolException` for a bad argument. `CallFilter` checks arguments against the schema, and turns
  every exception into a tool error with advice, and method names into tool names.
- Every `Methods.cs` entry must have a tool: the test `Every_agent_method_has_a_tool` calls each one through a tool
  and checks `ToolCatalog.ToolOfMethod`. Add a tool row there when you add an RPC method.
- Stdout is the protocol only. `Program` sends `Console.Out` to stderr. Never write to stdout.
- The server never passes `force`, never saves, closes only a game it started, and `plugin_call` refuses built-in
  methods.
- A tool that changes the game needs `[ChangesWorld]`: `CallFilter` then refuses it while `world.state` says the world
  is not the agent's (`--allow-own-world` switches that off). Tools without it are on the `Exempt` list in the tests.
- A launch belongs to `GameSession`, not to the call: a cancelled call doesn't stop it. An agent that answers up to
  10 minutes after the timeout still makes the game the server's.
- The first world of a game started with `-start:`/`-startContent:` only counts as the agent's when its container id is
  that one (`BootWorld`, `Worlds.CheckBootWorld`). The id comes from `WorldSessionComponent.SaveContainerId`
  on the server's game entity. The agent logs it as "First world: ...".
- Package `ModelContextProtocol` is pinned to 2.4.1: 2.5.0 has no net9.0 build, and its netstandard2.0 build crashes
  on .NET 9.
- Tests: `McpTests.cs` and `McpLaunchTests.cs` (stand-in run-game.ps1) in `tests/SE2.TestFramework.Protocol.Tests`.

## Record to test

- `Recorder` (agent, plain .NET) sees every call in `RpcServer.HandleAsync`. `src/SE2.TestFramework.Export` makes the C# test,
  offline, for the CLI and the MCP server.
- A new RPC method needs a row in `Mappings.All`: the call of `Se2Client`, whether it only reads, and its asserts. If its
  result has ids, add it to `Entities.Learn`. The test `Every_method_is_exported_and_compiles` fails without the row.
- Text from a recording gets into code only through `Code.Text`, and into comments only through `Code.Comment`.

## Loader for Steam's Launch Options

User docs: `docs/cli.md`, "Setup and the loader". Built, **not run in the game yet**.

- `src/SE2.TestFramework.Loader`: `LoaderPlugin` (game types), `LoaderRun` (plain .NET, linked into the tests). It compiles
  `LaunchFiles.cs` and `LaunchRequest.cs` of Protocol into itself, so it is one DLL. After a change of the request's format,
  raise `LaunchRequest.CurrentVersion`: an old loader then refuses, and says to run `setup` again.
- Only `Agent/Game/` and the loader use game types. compat-check does not check the loader: it has no features and no
  `SE2Core`. After a game update, build it and do a live run.
- By decompile of 4.1.1.97: `GameApp`'s constructor makes the `PluginHost`, and only then the engine.
  `PluginHost.TryAddFromAssembly` is what the game does for each `-plugins:` entry. `OnBeforeEngineInstantiated` hands out the
  `EngineBuilder`:
  `CrashHandlerCoreConfiguration.EnableCrashReportingOverride` (as `-forceDisableCrashReporting`), and the search paths of
  `LocalProjectLocator` (as `-globalProjectDirs:`). There is no clean way to get `-start:`: the agent loads the world from
  the menu (`Worlds.FollowStart`).
- Don't set `SaveCoreConfiguration.AutoSaveEnabled` (`-noAutosave`) from the loader: it is for the whole process, so a world the
  player opens later would not autosave. The agent loads every world of a loader run with `EnableAutosave = false` and the
  autosave guard. By decompile, a scenario is copied into SaveGames only by the startup autosave, which the guard skips.
- `StartCheck` makes sure that the guard is on and the reports are off. If not, `StartProblems` refuses every load.
- The loader adds the entries of every `-plugins:` argument after the first (`LoaderRun.AddOtherArguments`), never itself.
- A request names the process that waits (`OwnerPid`, `OwnerStartedAt`). When that is gone, the loader refuses it.
- `StartInfo` is what the agent believes the run was started with, from the loader or the command line. Don't read
  `Environment.GetCommandLineArgs()` elsewhere. After the loader the first world that comes up by itself is never the agent's.
- A game started without Steam hands over to a copy that Steam starts. The first one has no `SteamAppId` in its
  environment: the loader then leaves the request alone.
- Taking the request needs the rename and the exclusive open (`LaunchFile.Take`): a rename alone can succeed twice.
- `SteamWay` holds everything that touches Steam or the real folder. The tests replace `SteamWay.Default`.
- Check in a live run: that Steam passes the line on unchanged, that `SteamAppId` is set, that steam:// does not ask, both
  checks of `StartCheck`, that the player's own world still autosaves after a run, and `--direct` with the line set.
