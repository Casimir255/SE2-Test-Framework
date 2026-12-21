using System.Text.Json;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Export;

/// <summary>
/// Every agent method as a call of Se2Client. A new method needs a row here. Asserts are few, and only on what is the
/// same in every run: counts, names, switches and types. Never ids, times or exact measurements.
/// </summary>
internal static class Mappings
{
    /// <summary>For calls without parameters.</summary>
    private sealed record None;

    private const double PositionTolerance = 5, StatTolerance = 5;

    public static readonly IReadOnlyDictionary<string, Mapping> All = new Dictionary<string, Mapping>
    {
        [Methods.Ping] = Read<None, PingResult>("ping", (_, _) => "PingAsync()", (r, _, c) =>
        {
            // The fixture always has a world, the recording may have started in the menu.
            if (r.WorldLoaded)
                c.Is(true, ".WorldLoaded");
        }),
        [Methods.WorldState] = Read<None, WorldStateResult>("world", (_, _) => "GetWorldStateAsync()", (r, _, c) =>
        {
            if (r.State == "loaded")
                c.Equal(r.State, ".State");
        }),
        [Methods.WorldList] = Read<None, WorldListResult>("worlds", (_, _) => "ListWorldsAsync()"),
        // Without force: a test's world is the agent's own.
        [Methods.WorldMode] = Map<WorldModeParams, WorldModeResult>("worldMode", p => p.Mode == null, false, (p, _) =>
        {
            Writer.Require(p.Validate());
            return p.Mode == null ? "WorldModeAsync()" : $"WorldModeAsync({Code.Constant(typeof(WorldModes), p.Mode)})";
        }, (r, _, c) => c.Equal(r.Mode, ".Mode")),
        [Methods.ModsList] = Read<None, ModsListResult>("mods", (_, _) => "ListModsAsync()"),
        [Methods.ModsCheck] = Read<ModsCheckParams, ModsCheckResult>("modCheck", (p, w) => $"CheckModDefinitionsAsync({Checked(p, p.Validate(), w)})", (r, _, c) =>
        {
            if (r.Definitions.Count > 0 && r.Definitions.TrueForAll(d => d.Loaded))
                c.Line($"Assert.All({Statement.Result}.Definitions, d => Assert.True(d.Loaded, d.Id));");
            else
                for (int i = 0; i < Math.Min(r.Definitions.Count, 3); i++)
                    c.Is(r.Definitions[i].Loaded, $".Definitions[{i}].Loaded");
            c.Any(r.Errors.Count > 0, ".Errors");
        }),

        // ---- entities ----

        [Methods.EntitiesQuery] = Timed<EntitiesQueryParams, EntitiesQueryResult>("found", (p, w) => $"QueryEntitiesAsync({w.New(p)})", (r, p, c) =>
        {
            // Everything in the world is not a stable number, what was asked for is.
            if (!r.Truncated && (p.TypeContains ?? p.Selector) != null)
                c.Equal(r.TotalMatched, ".TotalMatched");
        }),
        [Methods.EntitiesGet] = Timed<EntitySelectorParams, EntityInfo>("entity",
            (p, w) => $"GetEntityAsync({w.Selector(p.Selector)}{(p.IncludeComponents ? ", includeComponents: true" : "")})",
            (r, _, c) => c.Equal(r.TypeName, ".TypeName")),
        [Methods.EntitiesDelete] = Change<EntitySelectorParams, DeleteResult>("deleted", (p, w) => $"DeleteEntityAsync({w.Selector(p.Selector)})",
            (r, _, c) => c.Equal(r.Deleted, ".Deleted")),
        [Methods.WaitUntil] = Read<WaitParams, WaitResult>("wait", (p, w) =>
        {
            Writer.Require(p.Condition.Validate());
            return $"WaitUntilAsync({w.New(p.Condition)}{Timeout(p.TimeoutMs)})";
        }, (r, _, c) => c.Is(r.Met, ".Met")),
        [Methods.BlueprintsList] = Read<None, List<BlueprintInfo>>("blueprints", (_, _) => "ListBlueprintsAsync()"),
        [Methods.BlueprintsCreate] = Change<BlueprintCreateParams, BlueprintCreateResult>("blueprint",
            (p, w) => $"CreateBlueprintAsync({w.Selector(p.Selector)}, {Code.Text(p.Name)})", (r, _, c) => c.Equal(r.Name, ".Name")),
        [Methods.GridsSpawn] = Change<SpawnParams, SpawnResult>("ship", (p, w) => $"SpawnGridAsync({w.New(p)})",
            (r, _, c) => c.Count(r.Grids.Count, ".Grids")),
        [Methods.GridsCreate] = Change<GridCreateParams, SpawnResult>("ship", (p, w) => $"CreateGridAsync({Checked(p, p.Validate(), w)})",
            (r, _, c) => c.Count(r.Grids.Count, ".Grids")),

        // ---- player and character ----

        [Methods.PlayerGet] = Timed<None, PlayerInfo>("player", (_, _) => "GetPlayerAsync()", (r, _, c) => c.Is(r.Seated, ".Seated")),
        [Methods.PlayerTeleport] = Change<TeleportParams, TeleportResult>("teleport", Teleport, (r, p, c) =>
        {
            c.Is(r.Ok, ".Ok");
            if (p.To == null)
                c.Near(Sum(p.Position, p.Offset), r.After, PositionTolerance, ".After!");
        }),
        [Methods.PlayerSit] = Change<BlockRef, PlayerInfo>("player", (p, w) => $"SitAsync({Checked(p, p.Validate(), w)})", (r, _, c) => c.Is(r.Seated, ".Seated")),
        [Methods.PlayerStand] = Change<None, PlayerInfo>("player", (_, _) => "StandAsync()", (r, _, c) => c.Is(r.Seated, ".Seated")),
        [Methods.PlayerRespawn] = Change<PlayerRespawnParams, PlayerRespawnResult>("respawn", (p, _) =>
        {
            Writer.Require(p.Validate());
            return $"RespawnPlayerAsync({Arguments(p.Position == null ? null : Code.Vector(p.Position), p.Force ? "force: true" : null)})";
        }, (r, p, c) =>
        {
            c.Is(r.Character.Alive, ".Character.Alive");
            c.Near(p.Position, r.Character.Position, PositionTolerance, ".Character.Position!");
        }),
        [Methods.CharacterGet] = Timed<CharacterParams, CharacterState>("character", (p, w) => $"GetCharacterAsync({Optional(p.Character, w)})", (r, _, c) =>
        {
            c.Is(r.Alive, ".Alive");
            c.Equal(r.Movement, ".Movement");
        }),
        [Methods.CharacterSet] = Change<CharacterSetParams, CharacterState>("character", (p, w) => $"SetCharacterAsync({Checked(p, p.Validate(), w)})", (r, p, c) =>
        {
            foreach (var (asked, stat, path) in new[] { (p.Health, r.Health, ".Health"), (p.Energy, r.Energy, ".Energy"), (p.Oxygen, r.Oxygen, ".Oxygen"), (p.Hydrogen, r.Hydrogen, ".Hydrogen") })
                if (asked != null)
                    c.Near(stat.Value, StatTolerance, path + ".Value");
        }),
        [Methods.CharacterKill] = Change<CharacterParams, CharacterState>("character", (p, w) => $"KillCharacterAsync({Optional(p.Character, w)})",
            (r, _, c) => c.Is(r.Alive, ".Alive")),
        [Methods.CharacterJetpack] = Map<CharacterJetpackParams, CharacterJetpackResult>("jetpack", p => p.On == null, false,
            (p, w) => $"CharacterJetpackAsync({Arguments(p.On is { } on ? Code.Bool(on) : null, p.Character == null ? null : $"character: {w.Selector(p.Character)}")})",
            (r, _, c) => c.Is(r.Jetpack, ".Jetpack")),

        // ---- simulation ----

        [Methods.SimState] = Read<None, SimState>("sim", (_, _) => "GetSimStateAsync()", (r, _, c) => c.Is(r.Paused, ".Paused")),
        [Methods.SimPause] = Read<None, SimState>("sim", (_, _) => "PauseAsync()", (r, _, c) => c.Is(r.Paused, ".Paused")),
        [Methods.SimResume] = Read<None, SimState>("sim", (_, _) => "ResumeAsync()", (r, _, c) => c.Is(r.Paused, ".Paused")),
        [Methods.SimStep] = Change<SimStepParams, SimState>("sim", (p, _) => $"StepAsync({Code.Number(p.Frames)})"),

        // ---- plugins and logs ----

        [Methods.PluginsList] = Read<None, List<PluginInfo>>("plugins", (_, _) => "ListPluginsAsync()", (r, _, c) =>
        {
            foreach (PluginInfo p in r.Where(p => p.Loaded && !IsAgent(p)).Take(3))
                c.Line($"Assert.Contains({Statement.Result}, p => p.Name == {Code.Text(p.Name)} && p.Loaded);");
        }),
        [Methods.PluginsPatches] = Read<PatchesParams, PatchesResult>("patches", (p, w) => $"ListPatchesAsync({w.New(p)})", (r, _, c) => c.Equal(r.Conflicts, ".Conflicts")),
        [Methods.LogMark] = Read<LogMarkParams, LogMark>("logMark", (p, _) => $"MarkAsync({(p.Label == null ? "" : Code.Text(p.Label))})"),
        [Methods.LogRead] = Timed<LogReadParams, LogReadResult>("log", (p, w) => $"ReadLogAsync({w.New(p)})", (r, p, c) =>
        {
            if (!string.IsNullOrEmpty(p.Contains))
                c.Any(r.Entries.Count > 0, ".Entries");
        }),
        [Methods.ErrorsSince] = Timed<ErrorsSinceParams, ErrorsSinceResult>("errors",
            (p, w) => $"GetErrorsAsync({Arguments(p.Since == 0 ? null : w.Since(p.Since, events: false), p.IncludeThrown ? "includeThrown: true" : null)})", (r, p, c) =>
        {
            // From the start of the game it would count errors of other tests.
            if (p.Since != 0)
                c.Any(r.Errors.Count > 0, ".Errors");
        }),

        // ---- blocks ----

        [Methods.BlocksList] = Timed<BlocksListParams, BlocksListResult>("blocks", (p, w) => $"ListBlocksAsync({w.New(p)})", (r, _, c) => c.Equal(r.TotalMatched, ".TotalMatched")),
        [Methods.BlocksGet] = Timed<BlockRef, BlockDetails>("block", (p, w) => $"GetBlockAsync({w.New(p)})", (r, _, c) =>
        {
            c.Equal(r.TypeId, ".TypeId");
            c.Is(r.Enabled, ".Enabled");
        }),
        [Methods.BlocksSet] = Change<BlockSetParams, BlockDetails>("block", (p, w) => $"SetBlockAsync({w.New(p)})", (r, p, c) =>
        {
            if (p.Enabled != null)
                c.Is(r.Enabled, ".Enabled");
            if (p.CustomName != null)
                c.Equal(r.CustomName, ".CustomName");
        }),
        [Methods.BlocksTypes] = Read<BlockTypesParams, BlockTypesResult>("blockTypes", (p, _) => $"ListBlockTypesAsync({Search(p.NameContains, p.Limit)})", (r, _, c) =>
        {
            // The number changes with game updates and mods.
            if (r.Types is [var only])
                c.Line($"Assert.Contains({Statement.Result}.Types, t => t.Name == {Code.Text(only.Name)});");
        }),
        [Methods.BlocksPlace] = Change<BlockPlaceParams, BlockPlaceResult>("placed", (p, w) => $"PlaceBlockAsync({Checked(p, p.Validate(), w)})",
            (r, _, c) => c.Equal(r.Block.TypeId, ".Block.TypeId")),
        [Methods.BlocksRemove] = Change<BlockRef, BlockRemoveResult>("removed", (p, w) => $"RemoveBlockAsync({Checked(p, p.Validate(), w)})", (r, _, c) =>
        {
            c.Equal(r.TypeId, ".TypeId");
            c.Equal(r.Grid.BlocksLeft, ".Grid.BlocksLeft");
        }),
        [Methods.BlocksDamage] = Change<BlockDamageParams, BlockDamageResult>("damage", (p, w) => $"DamageBlockAsync({Checked(p, p.ValidateDamage(), w)})",
            (r, _, c) => c.Is(r.Destroyed, ".Destroyed")),
        [Methods.BlocksRepair] = Change<BlockRepairParams, BlockRepairResult>("repair", (p, w) => $"RepairBlockAsync({Checked(p, p.ValidateRepair(), w)})",
            (r, _, c) => c.Near(r.HealthAfter, 0.05, ".HealthAfter")),

        // ---- grids and ships ----

        [Methods.GridsPower] = Map<GridPowerParams, GridPowerResult>("power", p => p.On == null, true,
            (p, w) => $"GridPowerAsync({w.Selector(p.Grid)}{Switch(p.On)})", (r, _, c) => c.Is(r.On, ".On")),
        [Methods.GridsStatic] = Map<GridStaticParams, GridStaticResult>("grid", p => p.Static == null, false,
            (p, w) => $"GridStaticAsync({w.Selector(p.Grid)}{Switch(p.Static)})", (r, _, c) => c.Is(r.Static, ".Static")),
        [Methods.GridsVelocity] = Map<GridVelocityParams, GridVelocityResult>("velocity", p => p.Linear == null && p.Angular == null, true, (p, w) =>
        {
            Writer.Require(p.Validate());
            return $"GridVelocityAsync({Arguments(w.Selector(p.Grid), p.Linear == null ? null : Code.Vector(p.Linear), p.Angular == null ? null : $"angular: {Code.Vector(p.Angular)}")})";
        }, (r, p, c) => c.Near(p.Linear, r.Linear, 1, ".Linear")),
        [Methods.ShipState] = Timed<ShipParams, ShipStateResult>("state", (p, w) => $"GetShipAsync({w.Selector(p.Grid)})", (r, _, c) =>
        {
            c.Is(r.Static, ".Static");
            c.Equal(r.Dampeners, ".Dampeners");
        }),
        [Methods.ShipControl] = Change<ShipControlParams, ShipControlResult>("flight", (p, w) => $"ControlShipAsync({Checked(p, p.Validate(), w)})", (r, _, c) =>
        {
            // How far it got before a stop is a matter of milliseconds.
            c.Is(r.Stopped, ".Stopped");
            if (!r.Stopped)
                c.Equal(r.TicksHeld, ".TicksHeld");
        }),
        [Methods.ShipStop] = Change<ShipParams, ShipStopResult>("stop", (p, w) => $"StopShipAsync({w.Selector(p.Grid)})"),
        [Methods.ShipDampeners] = Map<ShipDampenersParams, ShipDampenersResult>("dampeners", p => p.On == null, false,
            (p, w) => $"ShipDampenersAsync({w.Selector(p.Grid)}{Switch(p.On)})", (r, _, c) => c.Equal(r.Dampeners, ".Dampeners")),

        // ---- items ----

        [Methods.ItemsTypes] = Read<ItemsTypesParams, ItemsTypesResult>("itemTypes", (p, _) => $"ListItemTypesAsync({Search(p.NameContains, p.Limit)})", (r, _, c) =>
        {
            if (r.Items is [var only])
                c.Line($"Assert.Contains({Statement.Result}.Items, t => t.Name == {Code.Text(only.Name)});");
        }),
        [Methods.InventoryGet] = Timed<InventoryTarget, InventoryContents>("inventory", (p, w) => $"GetInventoryAsync({Checked(p, p.ValidateTarget(), w)})",
            (r, _, c) => c.Count(r.Inventories.Count, ".Inventories")),
        [Methods.InventoryAdd] = Change<InventoryAddParams, InventoryChange>("added", (p, w) => $"AddItemsAsync({Checked(p, p.Validate(), w)})", Amount),
        [Methods.InventoryRemove] = Change<InventoryRemoveParams, InventoryChange>("taken", (p, w) => $"RemoveItemsAsync({Checked(p, p.Validate(), w)})", Amount),
        [Methods.InventoryMove] = Change<InventoryMoveParams, InventoryChange>("moved", (p, w) => $"MoveItemsAsync({Checked(p, p.Validate(), w)})", Amount),

        // ---- environment ----

        [Methods.EnvGravity] = Timed<EnvPlaceParams, EnvGravityResult>("gravity", (p, w) => $"GetGravityAsync({Place(p, w)})", (r, _, c) => c.Near(r.G, 0.05, ".G")),
        [Methods.EnvSurface] = Timed<EnvPlaceParams, EnvSurfaceResult>("surface", (p, w) => $"GetSurfaceAsync({Place(p, w)})", (r, _, c) => c.Equal(r.PlanetName, ".PlanetName")),
        [Methods.EnvAir] = Timed<EnvAirParams, EnvAirResult>("air", (p, w) => $"GetAirAsync({Optional(p.Entity, w)})", (r, _, c) => c.Near(r.Density, 0.05, ".Density")),
        [Methods.EnvPlanets] = Read<None, EnvPlanetsResult>("planets", (_, _) => "ListPlanetsAsync()", (r, _, c) => c.Count(r.Planets.Count, ".Planets")),
        [Methods.EnvRaycast] = Timed<EnvRaycastParams, EnvRaycastResult>("ray", (p, w) => $"RaycastAsync({Checked(p, p.Validate(), w)})", (r, _, c) =>
        {
            c.Is(r.Hit, ".Hit");
            c.Equal(r.Kind, ".Kind");
        }),

        // ---- events ----

        [Methods.EventsMark] = Read<None, EventMark>("eventMark", (_, _) => "MarkEventsAsync()"),
        [Methods.EventsRead] = Timed<EventsReadParams, EventsReadResult>("events", (p, w) => $"ReadEventsAsync({Checked(p, p.Validate(), w)})", (r, p, c) =>
        {
            if (p.Since != null && p.Type != null)
                c.Any(r.TotalMatched > 0, ".Events");
        }),
        [Methods.EventsWait] = Read<EventsWaitParams, GameEvent>("happened", (p, w) => $"WaitForEventAsync({Checked(p, p.Validate(), w)})"),
        // Never to the recorded path: that file exists now, and screenshots don't overwrite.
        [Methods.Screenshot] = Read<ScreenshotParams, ScreenshotResult>("screenshot", (p, _) =>
        {
            Writer.Require(p.Validate());
            return $"TakeScreenshotAsync({(p.HideUi ? "hideUi: true" : "")})";
        }),
    };

    public static bool IsAgent(PluginInfo p) => p.Name == "SE2.TestFramework.Agent";

    // ---- making rows ----

    private static Mapping Read<P, R>(string variable, Func<P, Writer, string> call, Action<R, P, Checks>? check = null) where P : class where R : class =>
        Map(variable, _ => true, false, call, check);

    private static Mapping Timed<P, R>(string variable, Func<P, Writer, string> call, Action<R, P, Checks>? check = null) where P : class where R : class =>
        Map(variable, _ => true, true, call, check);

    private static Mapping Change<P, R>(string variable, Func<P, Writer, string> call, Action<R, P, Checks>? check = null) where P : class where R : class =>
        Map(variable, _ => false, false, call, check);

    private static Mapping Map<P, R>(string variable, Func<P, bool> reads, bool timed, Func<P, Writer, string> call, Action<R, P, Checks>? check) where P : class where R : class => new()
    {
        Variable = variable,
        Parameters = typeof(P),
        Reads = p => reads((P)p),
        Timed = timed,
        Call = (p, w) => $"Game.{call((P)p, w)}",
        Result = json => json.Deserialize<R>(TestExporter.Reading),
        Check = (r, p, c) => check?.Invoke((R)r, (P)p, c),
    };

    // ---- arguments ----

    private static string Arguments(params string?[] given) => string.Join(", ", given.Where(a => a != null));

    /// <summary>With what the client checks before it sends.</summary>
    private static string Checked(object p, string? problem, Writer w)
    {
        Writer.Require(problem);
        return w.New(p);
    }

    private static string Optional(string? selector, Writer w) => selector == null ? "" : w.Selector(selector);

    private static string Switch(bool? on) => on is { } b ? $", {Code.Bool(b)}" : "";

    private static string Timeout(int milliseconds) => milliseconds == new WaitParams().TimeoutMs ? "" : $", timeoutMs: {Code.Number(milliseconds)}";

    private static string Search(string? name, int limit) =>
        Arguments(name == null ? null : Code.Text(name), limit == new BlockTypesParams().Limit ? null : $"limit: {Code.Number(limit)}");

    private static string Place(EnvPlaceParams p, Writer w)
    {
        Writer.Require(p.Validate());
        return p.Point == null && p.Entity == null ? "" : w.New(p);
    }

    private static void Amount(InventoryChange r, object p, Checks c) =>
        c.Line($"Assert.Equal({Code.Number(r.Amount)}, {Statement.Result}.Amount, 0.001);");

    private static Vec3? Sum(Vec3? a, Vec3? b) => a == null || b == null ? a : EnvironmentMath.Add(a, b);

    private static string Teleport(TeleportParams p, Writer w)
    {
        // The client can't turn the player when it teleports to an entity.
        bool toEntity = p is { To: not null, Position: null, Orientation: null }, toPoint = p is { To: null, Position: not null };
        Writer.Require(toEntity || toPoint ? null : "it has no method for this mix of parameters.");
        if (toEntity)
            return $"TeleportPlayerToAsync({Arguments(w.Selector(p.To!), p.Offset == null ? null : Code.Vector(p.Offset))})";
        return $"TeleportPlayerAsync({Arguments(Code.Vector(Sum(p.Position, p.Offset)!), p.Orientation == null ? null : Code.Turn(p.Orientation))})";
    }
}
