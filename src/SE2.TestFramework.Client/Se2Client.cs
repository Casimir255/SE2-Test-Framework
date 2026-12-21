using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Client;

/// <summary>Error returned by the agent (a JSON-RPC error object) or by the transport.</summary>
public sealed class Se2RpcException(int code, string message) : Exception(message)
{
    public int Code { get; } = code;

    /// <summary>No agent listens there: the game is starting, closing or gone.</summary>
    public bool IsUnreachable => Message.StartsWith("Cannot reach agent", StringComparison.Ordinal);

    /// <summary>The agent refused because the world is the player's own, and it would take force.</summary>
    public bool IsPlayersWorld => Code == ErrorCodes.InvalidParams && Message.Contains("player's own", StringComparison.Ordinal);
}

/// <summary>
/// Typed async client for the in-game agent. Create it from the endpoint file the agent writes
/// (<see cref="FromEndpointFile"/>) or from an explicit <see cref="EndpointInfo"/>.
/// </summary>
public sealed class Se2Client : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly TimeSpan _timeout;
    private long _nextId;

    public EndpointInfo Endpoint { get; }

    /// <summary>The world every call of this client is meant for (<see cref="InWorld"/>). Null: any.</summary>
    public string? WorldId { get; }

    public Se2Client(EndpointInfo endpoint, HttpClient? http = null, TimeSpan? timeout = null)
    {
        Endpoint = endpoint;
        _ownsHttp = http == null;
        _timeout = timeout ?? TimeSpan.FromSeconds(30);
        // Per-call timeouts (CallAsync) instead of HttpClient.Timeout, so long calls can stretch.
        _http = http ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
    }

    private Se2Client(Se2Client other, string worldId) : this(other.Endpoint, other._http, other._timeout) => WorldId = worldId;

    /// <summary>
    /// The same client, for one world only: the agent refuses every call with <see cref="ErrorCodes.WorldChanged"/> once
    /// another world is open, or that one is the player's. Works as long as this client.
    /// </summary>
    /// <param name="worldId">From <see cref="WorldStateResult.WorldId"/>.</param>
    public Se2Client InWorld(string worldId) => new(this, worldId);

    /// <summary>
    /// Reads %LOCALAPPDATA%\se2-test-framework\agent.json (or <paramref name="path"/>). Throws if
    /// it is missing, or if the process that wrote it has exited (a stale file from an old run).
    /// </summary>
    public static Se2Client FromEndpointFile(string? path = null, bool checkProcess = true, TimeSpan? timeout = null)
    {
        var info = EndpointFile.TryRead(path)
            ?? throw new Se2RpcException(ErrorCodes.InternalError,
                $"No agent endpoint file at {path ?? EndpointFile.DefaultPath}. Is the game running with the agent plugin? Start it with 'se2test launch'.");
        if (checkProcess && !IsProcessAlive(info.Pid))
            throw new Se2RpcException(ErrorCodes.InternalError,
                $"Agent endpoint file is stale: process {info.Pid} is not running. Start the game with 'se2test launch'.");
        return new Se2Client(info, timeout: timeout);
    }

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    public Task<PingResult> PingAsync(CancellationToken ct = default) =>
        CallAsync<PingResult>(Methods.Ping, null, ct);

    public Task<EntitiesQueryResult> QueryEntitiesAsync(EntitiesQueryParams? query = null, CancellationToken ct = default) =>
        CallAsync<EntitiesQueryResult>(Methods.EntitiesQuery, query ?? new EntitiesQueryParams(), ct);

    public Task<TeleportResult> TeleportPlayerAsync(Vec3 position, Quat? orientation = null, CancellationToken ct = default) =>
        CallAsync<TeleportResult>(Methods.PlayerTeleport, new TeleportParams { Position = position, Orientation = orientation }, ct);

    /// <summary>Teleports the player to another entity (selector), plus a world-space offset.</summary>
    public Task<TeleportResult> TeleportPlayerToAsync(string selector, Vec3? offset = null, CancellationToken ct = default) =>
        CallAsync<TeleportResult>(Methods.PlayerTeleport, new TeleportParams { To = EntitySelector.Parse(selector).ToString(), Offset = offset }, ct);

    // ---- M1: lookups ----

    public Task<PlayerInfo> GetPlayerAsync(CancellationToken ct = default) =>
        CallAsync<PlayerInfo>(Methods.PlayerGet, null, ct);

    public Task<EntityInfo> GetEntityAsync(string selector, bool includeComponents = false, CancellationToken ct = default) =>
        CallAsync<EntityInfo>(Methods.EntitiesGet, new EntitySelectorParams { Selector = EntitySelector.Parse(selector).ToString(), IncludeComponents = includeComponents }, ct);

    public Task<DeleteResult> DeleteEntityAsync(string selector, CancellationToken ct = default) =>
        CallAsync<DeleteResult>(Methods.EntitiesDelete, new EntitySelectorParams { Selector = EntitySelector.Parse(selector).ToString() }, ct);

    // ---- M1: simulation ----

    public Task<SimState> GetSimStateAsync(CancellationToken ct = default) => CallAsync<SimState>(Methods.SimState, null, ct);
    public Task<SimState> PauseAsync(CancellationToken ct = default) => CallAsync<SimState>(Methods.SimPause, null, ct);
    public Task<SimState> ResumeAsync(CancellationToken ct = default) => CallAsync<SimState>(Methods.SimResume, null, ct);
    /// <summary>Steps a paused game, at most <see cref="SimStepParams.MaxFrames"/> ticks.</summary>
    public Task<SimState> StepAsync(int frames = 1, CancellationToken ct = default) =>
        CallAsync<SimState>(Methods.SimStep, new SimStepParams { Frames = frames }, ct, StepTimeout(frames));

    /// <summary>The agent gives up after 10 s and a tenth of a second per tick. Its answer has to arrive before this ends.</summary>
    internal static TimeSpan StepTimeout(int frames) => TimeSpan.FromSeconds(10 + frames / 10.0 + 15);

    /// <summary>Waits in game time for a condition. The HTTP timeout is stretched to cover <paramref name="timeoutMs"/>.</summary>
    public Task<WaitResult> WaitUntilAsync(WaitCondition condition, int timeoutMs = 10_000, CancellationToken ct = default)
    {
        if (condition.Validate() is { } problem)
            throw new ArgumentException(problem, nameof(condition));
        return CallAsync<WaitResult>(Methods.WaitUntil, new WaitParams { Condition = condition, TimeoutMs = timeoutMs }, ct,
            TimeSpan.FromMilliseconds(timeoutMs) + TimeSpan.FromSeconds(15));
    }

    // ---- M1: grids ----

    /// <summary>Local blueprints, and the subscribed Workshop ones that are downloaded.</summary>
    public Task<List<BlueprintInfo>> ListBlueprintsAsync(CancellationToken ct = default) =>
        CallAsync<List<BlueprintInfo>>(Methods.BlueprintsList, null, ct);

    /// <summary>Pastes a blueprint as new grid(s) and returns once they are in the world.</summary>
    public Task<SpawnResult> SpawnGridAsync(SpawnParams spawn, CancellationToken ct = default) =>
        CallAsync<SpawnResult>(Methods.GridsSpawn, spawn, ct, TimeSpan.FromSeconds(90));

    /// <summary>Makes a new grid out of one block, without a blueprint, and returns once it is in the world.</summary>
    public Task<SpawnResult> CreateGridAsync(GridCreateParams create, CancellationToken ct = default) =>
        CallAsync<SpawnResult>(Methods.GridsCreate, Valid(create, create.Validate()), ct);

    /// <summary>Saves a grid (and everything connected to it) as a new local blueprint.</summary>
    public Task<BlueprintCreateResult> CreateBlueprintAsync(string selector, string name, CancellationToken ct = default) =>
        CallAsync<BlueprintCreateResult>(Methods.BlueprintsCreate,
            new BlueprintCreateParams { Selector = EntitySelector.Parse(selector).ToString(), Name = name }, ct, TimeSpan.FromSeconds(90));

    // ---- M1: worlds ----

    public Task<WorldStateResult> GetWorldStateAsync(CancellationToken ct = default) => CallAsync<WorldStateResult>(Methods.WorldState, null, ct);
    public Task<WorldListResult> ListWorldsAsync(CancellationToken ct = default) => CallAsync<WorldListResult>(Methods.WorldList, null, ct);
    public Task<WorldStateResult> LoadWorldAsync(string save, CancellationToken ct = default) =>
        CallAsync<WorldStateResult>(Methods.WorldLoad, new WorldLoadParams { Save = save }, ct, TimeSpan.FromMinutes(5));
    public Task<WorldStateResult> CreateWorldAsync(string scenario, string? name = null, CancellationToken ct = default) =>
        CallAsync<WorldStateResult>(Methods.WorldCreate, new WorldCreateParams { Scenario = scenario, Name = name }, ct, TimeSpan.FromMinutes(5));
    /// <summary>Loads a save, optionally with a mode and mods. Unknown mods are an error before anything loads.</summary>
    public Task<WorldStateResult> LoadWorldAsync(WorldLoadParams load, CancellationToken ct = default) =>
        CallAsync<WorldStateResult>(Methods.WorldLoad, Valid(load, load.Validate()), ct, TimeSpan.FromMinutes(8));
    /// <summary>Creates a world from a scenario, optionally with a mode and mods.</summary>
    public Task<WorldStateResult> CreateWorldAsync(WorldCreateParams create, CancellationToken ct = default) =>
        CallAsync<WorldStateResult>(Methods.WorldCreate, Valid(create, create.Validate()), ct, TimeSpan.FromMinutes(8));
    /// <summary>Back to the main menu, without saving. Refused for the player's own world unless <paramref name="force"/>.</summary>
    public Task<WorldStateResult> UnloadWorldAsync(bool force = false, CancellationToken ct = default) =>
        CallAsync<WorldStateResult>(Methods.WorldUnload, new WorldUnloadParams { Force = force }, ct, TimeSpan.FromMinutes(2));

    // ---- M2: plugins, logs, errors ----

    /// <summary>Plugins the game was started with, and whether each one loaded.</summary>
    public Task<List<PluginInfo>> ListPluginsAsync(CancellationToken ct = default) =>
        CallAsync<List<PluginInfo>>(Methods.PluginsList, null, ct);

    /// <summary>Every method patched with Harmony, by whom, and where two plugins patch the same one.</summary>
    public Task<PatchesResult> ListPatchesAsync(PatchesParams? filter = null, CancellationToken ct = default) =>
        CallAsync<PatchesResult>(Methods.PluginsPatches, filter ?? new PatchesParams(), ct);

    /// <summary>Marks the current point in the logs, for <see cref="ReadLogAsync"/> and <see cref="GetErrorsAsync"/>.</summary>
    public Task<LogMark> MarkAsync(string? label = null, CancellationToken ct = default) =>
        CallAsync<LogMark>(Methods.LogMark, new LogMarkParams { Label = label }, ct);

    public Task<LogReadResult> ReadLogAsync(LogReadParams? read = null, CancellationToken ct = default) =>
        CallAsync<LogReadResult>(Methods.LogRead, read ?? new LogReadParams(), ct);

    /// <summary>Exceptions, failed assertions and error lines the game logged since a mark.</summary>
    public Task<ErrorsSinceResult> GetErrorsAsync(long since = 0, bool includeThrown = false, CancellationToken ct = default) =>
        CallAsync<ErrorsSinceResult>(Methods.ErrorsSince, new ErrorsSinceParams { Since = since, IncludeThrown = includeThrown }, ct);

    // ---- M3: blocks and power ----

    /// <summary>The blocks of one grid (attached subgrids are separate grids).</summary>
    public Task<BlocksListResult> ListBlocksAsync(BlocksListParams query, CancellationToken ct = default) =>
        CallAsync<BlocksListResult>(Methods.BlocksList, query, ct);

    /// <summary>One block with its settings.</summary>
    public Task<BlockDetails> GetBlockAsync(BlockRef block, CancellationToken ct = default) =>
        CallAsync<BlockDetails>(Methods.BlocksGet, block, ct);

    /// <summary>Switches, renames or configures a block, and returns it as it is a few ticks later.</summary>
    public Task<BlockDetails> SetBlockAsync(BlockSetParams change, CancellationToken ct = default) =>
        CallAsync<BlockDetails>(Methods.BlocksSet, change, ct);

    /// <summary>A grid's switch, resource totals, batteries and tanks. <paramref name="on"/> switches the grid first.</summary>
    public Task<GridPowerResult> GridPowerAsync(string grid, bool? on = null, CancellationToken ct = default) =>
        CallAsync<GridPowerResult>(Methods.GridsPower, new GridPowerParams { Grid = EntitySelector.Parse(grid).ToString(), On = on }, ct);

    // ---- M3: items and inventories ----

    /// <summary>The items the game knows, by stable name.</summary>
    public Task<ItemsTypesResult> ListItemTypesAsync(string? nameContains = null, int limit = 200, CancellationToken ct = default) =>
        CallAsync<ItemsTypesResult>(Methods.ItemsTypes, new ItemsTypesParams { NameContains = nameContains, Limit = limit }, ct);

    /// <summary>The inventories of a character or block.</summary>
    public Task<InventoryContents> GetInventoryAsync(InventoryTarget target, CancellationToken ct = default) =>
        CallAsync<InventoryContents>(Methods.InventoryGet, Valid(target, target.ValidateTarget()), ct);

    /// <summary>Puts new items into a target. Fewer than asked is not an error unless AllOrNothing: check Amount and Note.</summary>
    public Task<InventoryChange> AddItemsAsync(InventoryAddParams add, CancellationToken ct = default) =>
        CallAsync<InventoryChange>(Methods.InventoryAdd, Valid(add, add.Validate()), ct);

    /// <summary>Deletes items from a target.</summary>
    public Task<InventoryChange> RemoveItemsAsync(InventoryRemoveParams remove, CancellationToken ct = default) =>
        CallAsync<InventoryChange>(Methods.InventoryRemove, Valid(remove, remove.Validate()), ct);

    /// <summary>Moves items between two targets, however far apart unless Conveyors is set.</summary>
    public Task<InventoryChange> MoveItemsAsync(InventoryMoveParams move, CancellationToken ct = default) =>
        CallAsync<InventoryChange>(Methods.InventoryMove, Valid(move, move.Validate()), ct);

    // ---- M3: ships and seats ----

    /// <summary>
    /// Flies a grid that has no pilot, and returns after the last tick. In a paused game it waits for StepAsync or
    /// ResumeAsync: start it without awaiting, wait until GetShipAsync shows Control, then step.
    /// Cancelling the token only stops the waiting; StopShipAsync stops the ship's inputs.
    /// </summary>
    public Task<ShipControlResult> ControlShipAsync(ShipControlParams control, CancellationToken ct = default) =>
        CallAsync<ShipControlResult>(Methods.ShipControl, Valid(control, control.Validate()), ct,
            ShipControlParams.LongestRun(control.Ticks) + TimeSpan.FromSeconds(20));

    /// <summary>Ends a running ControlShipAsync now and zeroes the grid's inputs. The ship keeps its speed unless dampeners are on.</summary>
    public Task<ShipStopResult> StopShipAsync(string grid, CancellationToken ct = default) =>
        CallAsync<ShipStopResult>(Methods.ShipStop, new ShipParams { Grid = EntitySelector.Parse(grid).ToString() }, ct);

    /// <summary>Reads a grid's dampeners. <paramref name="on"/> switches them first.</summary>
    public Task<ShipDampenersResult> ShipDampenersAsync(string grid, bool? on = null, CancellationToken ct = default) =>
        CallAsync<ShipDampenersResult>(Methods.ShipDampeners, new ShipDampenersParams { Grid = EntitySelector.Parse(grid).ToString(), On = on }, ct);

    /// <summary>A grid's mass, motion, dampeners, pilot, thrust and running control.</summary>
    public Task<ShipStateResult> GetShipAsync(string grid, CancellationToken ct = default) =>
        CallAsync<ShipStateResult>(Methods.ShipState, new ShipParams { Grid = EntitySelector.Parse(grid).ToString() }, ct);

    /// <summary>Seats the local player's character in a cockpit or seat, from any distance the client can see it.</summary>
    public Task<PlayerInfo> SitAsync(BlockRef seat, CancellationToken ct = default) =>
        CallAsync<PlayerInfo>(Methods.PlayerSit, Valid(seat, seat.Validate()), ct);

    /// <summary>Takes the local player's character out of its seat.</summary>
    public Task<PlayerInfo> StandAsync(CancellationToken ct = default) =>
        CallAsync<PlayerInfo>(Methods.PlayerStand, null, ct);

    // ---- M3: characters ----

    /// <summary>A character's stats, movement, jetpack, dampeners and seat. Default: the local player's, dead or alive.</summary>
    public Task<CharacterState> GetCharacterAsync(string? character = null, CancellationToken ct = default) =>
        CallAsync<CharacterState>(Methods.CharacterGet, new CharacterParams { Character = Normalized(character) }, ct);

    /// <summary>Sets health, energy, oxygen or hydrogen, in creative too. All or nothing; health 0 is refused.</summary>
    public Task<CharacterState> SetCharacterAsync(CharacterSetParams set, CancellationToken ct = default) =>
        CallAsync<CharacterState>(Methods.CharacterSet, Valid(set, set.Validate()), ct);

    /// <summary>
    /// Kills a character and returns once it is dead. The game respawns the player by itself a few seconds later, unless
    /// there is a respawn point to choose: <see cref="RespawnPlayerAsync"/> covers both.
    /// </summary>
    public Task<CharacterState> KillCharacterAsync(string? character = null, CancellationToken ct = default) =>
        CallAsync<CharacterState>(Methods.CharacterKill, new CharacterParams { Character = Normalized(character) }, ct);

    /// <summary>Reads a character's jetpack. <paramref name="on"/> switches it first.</summary>
    public Task<CharacterJetpackResult> CharacterJetpackAsync(bool? on = null, string? character = null, CancellationToken ct = default) =>
        CallAsync<CharacterJetpackResult>(Methods.CharacterJetpack, new CharacterJetpackParams { Character = Normalized(character), On = on }, ct);

    /// <summary>
    /// Respawns the dead local player without a choice in the game, and returns once the player controls the new character.
    /// <paramref name="force"/> kills a living character first; without it, a living player is an error.
    /// </summary>
    public Task<PlayerRespawnResult> RespawnPlayerAsync(Vec3? position = null, bool force = false, CancellationToken ct = default)
    {
        var p = new PlayerRespawnParams { Position = position, Force = force };
        return CallAsync<PlayerRespawnResult>(Methods.PlayerRespawn, Valid(p, p.Validate()), ct, PlayerRespawnParams.LongestRun + TimeSpan.FromSeconds(15));
    }

    private static string? Normalized(string? selector) => selector == null ? null : EntitySelector.Parse(selector).ToString();

    // ---- M3: environment ----

    /// <summary>Gravity at a point or an entity. Default: the local player.</summary>
    public Task<EnvGravityResult> GetGravityAsync(EnvPlaceParams? place = null, CancellationToken ct = default) =>
        CallAsync<EnvGravityResult>(Methods.EnvGravity, Checked(place), ct);

    /// <summary>What a ray hits first. Without a start it starts at the local player.</summary>
    public Task<EnvRaycastResult> RaycastAsync(EnvRaycastParams ray, CancellationToken ct = default) =>
        CallAsync<EnvRaycastResult>(Methods.EnvRaycast, Valid(ray, ray.Validate()), ct);

    public Task<EnvPlanetsResult> ListPlanetsAsync(CancellationToken ct = default) =>
        CallAsync<EnvPlanetsResult>(Methods.EnvPlanets, null, ct);

    /// <summary>Altitude above the nearest planet's generated terrain. Default: the local player's.</summary>
    public Task<EnvSurfaceResult> GetSurfaceAsync(EnvPlaceParams? place = null, CancellationToken ct = default) =>
        CallAsync<EnvSurfaceResult>(Methods.EnvSurface, Checked(place), ct);

    /// <summary>Air density at a character, grid, block or floating object. Default: the local player's character.</summary>
    public Task<EnvAirResult> GetAirAsync(string? entity = null, CancellationToken ct = default) =>
        CallAsync<EnvAirResult>(Methods.EnvAir, new EnvAirParams { Entity = Normalized(entity) }, ct);

    private static EnvPlaceParams Checked(EnvPlaceParams? place)
    {
        place ??= new EnvPlaceParams();
        return Valid(place, place.Validate());
    }

    // ---- M3: world setup ----

    /// <summary>The whole world's mode, creative or survival. <paramref name="mode"/> sets it first; a world the agent did not load needs force.</summary>
    public Task<WorldModeResult> WorldModeAsync(string? mode = null, bool force = false, CancellationToken ct = default)
    {
        var p = new WorldModeParams { Mode = mode, Force = force };
        return CallAsync<WorldModeResult>(Methods.WorldMode, Valid(p, p.Validate()), ct, TimeSpan.FromSeconds(60));
    }

    /// <summary>Content mods on this computer, and those active in the loaded world.</summary>
    public Task<ModsListResult> ListModsAsync(CancellationToken ct = default) =>
        CallAsync<ModsListResult>(Methods.ModsList, null, ct);

    /// <summary>Whether definitions are loaded in this world, and the errors that name them. ModCheck does the whole test of a mod.</summary>
    public Task<ModsCheckResult> CheckModDefinitionsAsync(ModsCheckParams check, CancellationToken ct = default) =>
        CallAsync<ModsCheckResult>(Methods.ModsCheck, Valid(check, check.Validate()), ct);

    // ---- M3: building and damage ----

    /// <summary>The blocks the game knows, by stable name.</summary>
    public Task<BlockTypesResult> ListBlockTypesAsync(string? nameContains = null, int limit = 200, CancellationToken ct = default) =>
        CallAsync<BlockTypesResult>(Methods.BlocksTypes, new BlockTypesParams { NameContains = nameContains, Limit = limit }, ct);

    /// <summary>Adds a complete block to a grid, no items needed.</summary>
    public Task<BlockPlaceResult> PlaceBlockAsync(BlockPlaceParams place, CancellationToken ct = default) =>
        CallAsync<BlockPlaceResult>(Methods.BlocksPlace, Valid(place, place.Validate()), ct);

    /// <summary>Removes one block. The result says what is left of the grid.</summary>
    public Task<BlockRemoveResult> RemoveBlockAsync(BlockRef block, CancellationToken ct = default) =>
        CallAsync<BlockRemoveResult>(Methods.BlocksRemove, Valid(block, block.Validate()), ct);

    /// <summary>Damages a block, by health points or by a share of its maximum health.</summary>
    public Task<BlockDamageResult> DamageBlockAsync(BlockDamageParams damage, CancellationToken ct = default) =>
        CallAsync<BlockDamageResult>(Methods.BlocksDamage, Valid(damage, damage.ValidateDamage()), ct);

    /// <summary>Repairs and finishes a block, fully or by a share, no items needed.</summary>
    public Task<BlockRepairResult> RepairBlockAsync(BlockRepairParams repair, CancellationToken ct = default) =>
        CallAsync<BlockRepairResult>(Methods.BlocksRepair, Valid(repair, repair.ValidateRepair()), ct);

    /// <summary>A grid's velocity in world space (m/s, rad/s). What is given is set first.</summary>
    public Task<GridVelocityResult> GridVelocityAsync(string grid, Vec3? linear = null, Vec3? angular = null, CancellationToken ct = default)
    {
        var p = new GridVelocityParams { Grid = EntitySelector.Parse(grid).ToString(), Linear = linear, Angular = angular };
        return CallAsync<GridVelocityResult>(Methods.GridsVelocity, Valid(p, p.Validate()), ct);
    }

    /// <summary>Whether a grid is static (a station). <paramref name="isStatic"/> changes it first.</summary>
    public Task<GridStaticResult> GridStaticAsync(string grid, bool? isStatic = null, CancellationToken ct = default) =>
        CallAsync<GridStaticResult>(Methods.GridsStatic, new GridStaticParams { Grid = EntitySelector.Parse(grid).ToString(), Static = isStatic }, ct);

    // ---- M3: events and screenshots ----

    /// <summary>Marks the current point in the game events, for <see cref="ReadEventsAsync"/> and <see cref="WaitForEventAsync"/>.</summary>
    public Task<EventMark> MarkEventsAsync(CancellationToken ct = default) => CallAsync<EventMark>(Methods.EventsMark, null, ct);

    /// <summary>Recorded game events: entities added and removed, blocks damaged and destroyed, players seated and unseated.</summary>
    public Task<EventsReadResult> ReadEventsAsync(EventsReadParams? read = null, CancellationToken ct = default)
    {
        read ??= new EventsReadParams();
        return CallAsync<EventsReadResult>(Methods.EventsRead, Valid(read, read.Validate()), ct);
    }

    /// <summary>
    /// The first matching event after a mark, also when it already happened. Take the mark before doing what causes
    /// the event. Throws <see cref="Se2RpcException"/> with <see cref="ErrorCodes.EngineTimeout"/> when none comes in time.
    /// </summary>
    public Task<GameEvent> WaitForEventAsync(EventsWaitParams wait, CancellationToken ct = default) =>
        CallAsync<GameEvent>(Methods.EventsWait, Valid(wait, wait.Validate()), ct,
            TimeSpan.FromMilliseconds(wait.TimeoutMs) + TimeSpan.FromSeconds(15));

    /// <summary>
    /// Saves the game view as a new .png or .jpg file and returns when it is written. <paramref name="path"/> is a full
    /// path; the default is a new file in %LOCALAPPDATA%\se2-test-framework\screenshots.
    /// </summary>
    public Task<ScreenshotResult> TakeScreenshotAsync(string? path = null, bool hideUi = false, CancellationToken ct = default)
    {
        var p = new ScreenshotParams { Path = path, HideUi = hideUi };
        return CallAsync<ScreenshotResult>(Methods.Screenshot, Valid(p, p.Validate()), ct, TimeSpan.FromSeconds(45));
    }

    // ---- recording ----

    /// <summary>Records every call the agent gets from now on, whoever sends it. Fails while a recording runs, and when nobody has got the last one yet, unless <paramref name="discard"/>.</summary>
    public Task<RecordStateResult> StartRecordingAsync(string? name = null, bool includeStatus = false, bool discard = false, CancellationToken ct = default)
    {
        var p = new RecordStartParams { Name = name, IncludeStatus = includeStatus, Discard = discard };
        return CallAsync<RecordStateResult>(Methods.RecordStart, Valid(p, p.Validate()), ct);
    }

    /// <summary>
    /// Ends the recording and returns it. The agent keeps it until the next one starts or the game closes. With
    /// <paramref name="notKept"/> no next one starts before <see cref="GetRecordingAsync"/>.
    /// </summary>
    public Task<Recording> StopRecordingAsync(bool notKept = false, CancellationToken ct = default) =>
        CallAsync<Recording>(Methods.RecordStop, notKept ? new RecordStopParams { NotKept = true } : null, ct, TimeSpan.FromMinutes(2));

    /// <summary>The recording that runs, so far, or else the last one.</summary>
    public Task<Recording> GetRecordingAsync(CancellationToken ct = default) =>
        CallAsync<Recording>(Methods.RecordGet, null, ct, TimeSpan.FromMinutes(2));

    public Task<RecordStateResult> GetRecordingStateAsync(CancellationToken ct = default) =>
        CallAsync<RecordStateResult>(Methods.RecordState, null, ct);

    /// <summary>Checked here too: JSON can't even carry a NaN amount.</summary>
    private static T Valid<T>(T parameters, string? problem) =>
        problem == null ? parameters : throw new ArgumentException(problem, nameof(parameters));

    /// <summary>
    /// Calls a plugin's own [TestRpc] method. <paramref name="parameters"/> is an object whose property
    /// names match the method's parameters, e.g. <c>new { speed = 5 }</c>. Null when the method returns nothing.
    /// </summary>
    public Task<T?> CallPluginAsync<T>(string method, object? parameters = null, CancellationToken ct = default, TimeSpan? timeout = null) =>
        SendAsync<T>(method, parameters, ct, timeout);

    /// <summary>Calls a plugin's own [TestRpc] method and ignores what it returns.</summary>
    public Task CallPluginAsync(string method, object? parameters = null, CancellationToken ct = default) =>
        SendAsync<System.Text.Json.JsonElement?>(method, parameters, ct, null);

    /// <summary>Raw call: sends one JSON-RPC request and returns the typed result or throws <see cref="Se2RpcException"/>.</summary>
    public async Task<T> CallAsync<T>(string method, object? parameters, CancellationToken ct = default, TimeSpan? timeout = null) =>
        await SendAsync<T>(method, parameters, ct, timeout).ConfigureAwait(false)
            ?? throw new Se2RpcException(ErrorCodes.InternalError, $"Agent returned an empty result for {method}.");

    private async Task<T?> SendAsync<T>(string method, object? parameters, CancellationToken ct, TimeSpan? timeout)
    {
        // Long calls (wait.until, world.load) pass a longer timeout than the client default.
        TimeSpan limit = timeout is { } t && t > _timeout ? t : _timeout;
        CancellationToken callerCt = ct;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(limit);
        ct = timeoutCts.Token;
        var request = JsonRpcRequest.Create(Interlocked.Increment(ref _nextId), method, parameters) with { World = WorldId };
        using var msg = new HttpRequestMessage(HttpMethod.Post, Endpoint.RpcUri)
        {
            Content = JsonContent.Create(request, options: Json.Options),
        };
        msg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Endpoint.Token);

        HttpResponseMessage resp;
        try
        {
            resp = await _http.SendAsync(msg, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new Se2RpcException(ErrorCodes.InternalError, $"Cannot reach agent at {Endpoint.RpcUri}: {ex.Message}");
        }
        catch (OperationCanceledException) when (!callerCt.IsCancellationRequested)
        {
            throw new Se2RpcException(ErrorCodes.EngineTimeout, $"No reply to {method} within {limit.TotalSeconds:0.#}s (raise --timeout?).");
        }

        using (resp)
        {
            JsonRpcResponse? body = null;
            try { body = await resp.Content.ReadFromJsonAsync<JsonRpcResponse>(Json.Options, ct).ConfigureAwait(false); }
            catch (System.Text.Json.JsonException) { }

            if (body?.Error is { } err)
                throw new Se2RpcException(err.Code, err.Message);
            if (!resp.IsSuccessStatusCode || body == null)
                throw new Se2RpcException(ErrorCodes.InternalError, $"Agent replied HTTP {(int)resp.StatusCode} with no JSON-RPC body.");
            return body.ResultAs<T>();
        }
    }

    public void Dispose()
    {
        if (_ownsHttp)
            _http.Dispose();
    }
}
