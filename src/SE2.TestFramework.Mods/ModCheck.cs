using SE2.TestFramework.Client;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Mods;

public enum ModCheckStatus { Passed, Failed, Skipped }

/// <summary>What became of one definition.</summary>
public sealed record ModCheckEntry
{
    public required Guid Guid { get; init; }
    public required string Name { get; init; }
    /// <summary>block, item, prefab or other.</summary>
    public required string Kind { get; init; }
    /// <summary>Relative to the mod folder.</summary>
    public required string File { get; init; }
    public required ModCheckStatus Status { get; init; }
    /// <summary>Why it failed, or what was skipped.</summary>
    public string? Reason { get; init; }

    public override string ToString() => $"{Status.ToString().ToLowerInvariant(),-7} {Kind,-6} {Name}{(Reason == null ? "" : $": {Reason}")}";
}

/// <param name="Problems">What is wrong with the mod as a whole, or can't be told apart by definition.</param>
public sealed record ModCheckResult(string Folder, string? Mod, IReadOnlyList<ModCheckEntry> Definitions, IReadOnlyList<string> Problems)
{
    /// <summary>What the game logged that may or may not have to do with the mod. Doesn't fail it.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
    public bool Passed => Problems.Count == 0 && Failed == 0;
    public int Failed => Definitions.Count(d => d.Status == ModCheckStatus.Failed);
    public int Skipped => Definitions.Count(d => d.Status == ModCheckStatus.Skipped);

    /// <summary>What the CLI and the MCP server answer.</summary>
    public object ToJson() => new
    {
        Folder,
        Mod,
        Passed,
        Failed,
        Skipped,
        Problems,
        Warnings,
        Definitions = Definitions.Select(d => new { d.Guid, d.Name, d.Kind, d.File, Status = d.Status.ToString().ToLowerInvariant(), d.Reason }),
    };

    /// <summary>One problem, warning or definition per line, failures first.</summary>
    public override string ToString() => string.Join(Environment.NewLine,
        Problems.Select(p => "problem " + p).Concat(Warnings.Select(w => "warning " + w)).Concat(Definitions.OrderBy(d => d.Status switch { ModCheckStatus.Failed => 0, ModCheckStatus.Skipped => 1, _ => 2 }).Select(d => d.ToString())));
}

public sealed record ModCheckOptions
{
    /// <summary>How long a new block may take to work.</summary>
    public TimeSpan BlockTimeout { get; init; } = TimeSpan.FromSeconds(5);
    /// <summary>Wait after each step, so that an error it causes is in the log.</summary>
    public TimeSpan LogDelay { get; init; } = TimeSpan.FromMilliseconds(200);
}

/// <summary>
/// Tests a content mod in the running game: every definition is loaded, every block can be built and works, every item
/// fits an inventory, and none of that logs an error.
/// </summary>
public static class ModCheck
{
    private const string Player = "player:local";
    /// <summary>From the player to the test blocks, in metres: away from what is built there.</summary>
    private const double Distance = 1000;

    /// <summary>
    /// Needs a world that the agent loaded, with the mod active (se2test launch --mod). Each block gets a grid of its own
    /// far above the player, which is deleted again. Each item goes into the player's inventory and out again.
    /// Throws a <see cref="ModException"/> when the mod can't be checked here.
    /// </summary>
    public static async Task<ModCheckResult> RunAsync(Se2Client client, string folder, ModCheckOptions? options = null, CancellationToken ct = default)
    {
        if (!Directory.Exists(folder))
            throw new ModException($"No such mod folder: {folder}");
        ModFolder mod = ModFolder.Load(folder);
        if (mod.ProjectId is not { } id)
            throw new ModException($"{mod.Folder} is not a mod: {string.Join(" ", mod.Problems.Select(p => p.Message).DefaultIfEmpty("its project file has no id."))}");
        // Every call from here on is for this world only: the player may open one of their own at any time.
        Se2Client here = client.InWorld(await FindWorldAsync(client, mod, ct).ConfigureAwait(false));
        try
        {
            await CheckWorldAsync(here, mod, id, ct).ConfigureAwait(false);
            return await new Run(here, mod, options ?? new(), ct).AllAsync().ConfigureAwait(false);
        }
        catch (Se2RpcException ex) when (ex.Code == ErrorCodes.WorldChanged)
        {
            throw new ModException($"The check stopped: {ex.Message}");
        }
    }

    private static string Launch(ModFolder mod) => $"se2test launch --mod \"{mod.Folder}\"";

    /// <summary>The id of the open world, if it is the agent's.</summary>
    private static async Task<string> FindWorldAsync(Se2Client client, ModFolder mod, CancellationToken ct)
    {
        WorldStateResult world = await client.GetWorldStateAsync(ct).ConfigureAwait(false);
        if (world.State != "loaded")
            throw new ModException($"No world is loaded. Start the game with the mod: {Launch(mod)}");
        if (!world.LoadedByAgent)
            throw new ModException("The player opened this world, and the check builds things in it. Load a throwaway world with the mod instead.");
        return world.WorldId ?? throw new ModException("The agent in the game is older than this version of the framework. Start the game again with se2test launch.");
    }

    private static async Task CheckWorldAsync(Se2Client client, ModFolder mod, Guid id, CancellationToken ct)
    {
        string launch = Launch(mod);
        ModsListResult mods = await client.ListModsAsync(ct).ConfigureAwait(false);
        if (mods.Active?.FirstOrDefault(m => Is(m, id)) is not { } active)
            throw new ModException($"{mod.Name ?? mod.Folder} is not active in the loaded world. Close the game, then: {launch}");
        if (active.Source != ContentSources.Local)
            throw new ModException($"The world has the Workshop version of {mod.Name ?? mod.Folder}, not the one in {mod.Folder}. Close the game, then: {launch}");
        var here = mods.Available.Where(m => Is(m, id) && m.Path != null).Select(m => Path.TrimEndingDirectorySeparator(Path.GetFullPath(m.Path!))).ToList();
        if (here.Count > 0 && !here.Contains(mod.Folder, StringComparer.OrdinalIgnoreCase))
            throw new ModException($"The game has this mod from {here[0]}, not from {mod.Folder}.");
        if ((await client.GetSimStateAsync(ct).ConfigureAwait(false)).Paused)
            throw new ModException("The simulation is paused, so no block would start to work. Resume it first: se2test sim resume");
    }

    private static bool Is(ModInfo mod, Guid id) => Guid.TryParse(mod.Id, out Guid g) && g == id;

    /// <summary>One run. Definitions are checked one after the other, so an error about the mod belongs to the last one.</summary>
    private sealed class Run(Se2Client client, ModFolder mod, ModCheckOptions options, CancellationToken ct)
    {
        private readonly string _run = Guid.NewGuid().ToString("N")[..8];
        private readonly List<string> _problems = [];
        private readonly List<string> _warnings = [];
        private readonly ModErrors _about = new(mod);
        /// <summary>What the game had logged before the first step.</summary>
        private HashSet<string> _before = [];
        /// <summary>Errors during the steps that don't name the mod: the ones the game logged before too, and new ones.</summary>
        private readonly List<string> _old = [], _new = [];
        private Vec3? _place;
        private int _grids;
        /// <summary>Set when the game or its world is gone. Nothing after that can be checked.</summary>
        private string? _gone;

        public async Task<ModCheckResult> AllAsync()
        {
            _problems.AddRange(mod.Problems.Where(p => p.Severity == ModSeverity.Error).Select(p => p.ToString()));
            if (mod.Definitions.Count == 0)
                _problems.Add("The mod has no definitions, so there is nothing to check.");
            if (ModLaunch.IsStale(mod))
                _problems.Add("Assets has changed since the mod was built, so this is a check of the old Content. Build the mod and start the game again.");
            if (ModLaunch.BuiltAt(mod) is { } built && built > client.Endpoint.StartedAt)
                _problems.Add("Content was built after the game started, so the game may have the old one. Start the game again.");

            // One that changes a definition of the game has no id of its own in the game.
            var wanted = mod.Definitions.Select(d => (Definition: d, Id: d.IsOverride && d.BaseGuid is { } changed ? changed : d.Guid)).ToList();
            var query = new ModsCheckParams
            {
                Definitions = [.. wanted.Select(w => new ExpectedDefinition
                {
                    Id = w.Id.ToString(),
                    Kind = Name(w.Definition.Kind),
                    Override = w.Definition.IsOverride && w.Definition.Guid != Guid.Empty ? w.Definition.Guid.ToString() : null,
                })],
                Project = mod.ProjectId.ToString(),
                Mentions = _about.Mentions,
            };
            _before = [.. (await client.GetErrorsAsync(0, ct: ct).ConfigureAwait(false)).Errors.Select(e => LogLines.Short(e.Message))];
            ModsCheckResult loaded = await client.CheckModDefinitionsAsync(query, ct).ConfigureAwait(false);
            if (loaded.Definitions.Count != wanted.Count)
                throw new ModException("The agent in the game doesn't fit this version of the framework. Start the game again with se2test launch.");
            if (loaded.Warning != null)
                _problems.Add(loaded.Warning);

            var entries = new List<ModCheckEntry>();
            var left = loaded.Errors.ToList();
            for (int i = 0; i < wanted.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                ModDefinition definition = wanted[i].Definition;
                var errors = loaded.Errors.Where(e => _about.Names(e.Message, definition)).ToList();
                left.RemoveAll(errors.Contains);
                entries.Add(await CheckAsync(definition, loaded.Definitions[i], errors).ConfigureAwait(false));
            }
            Add(_problems, "The game logged", left.Where(e => _about.Of(e.Message) == Blame.Mod).Select(e => LogLines.Short(e.Message)));
            Add(_warnings, "The game logged, maybe about another mod", left.Where(e => _about.Of(e.Message) == Blame.Unclear).Select(e => LogLines.Short(e.Message)));
            Add(_warnings, "The game logged during the check, without naming the mod", _new);
            Add(_warnings, "The game went on logging what it did before the check", _old);
            return new ModCheckResult(mod.Folder, mod.Name, entries, _problems) { Warnings = _warnings };
        }

        private static void Add(List<string> to, string what, IEnumerable<string> logged) =>
            to.AddRange(LogLines.Group(logged).Select(l => $"{what}: {l}"));

        private static string Name(ModDefinitionKind kind) => kind.ToString().ToLowerInvariant();

        private async Task<ModCheckEntry> CheckAsync(ModDefinition definition, CheckedDefinition game, List<ErrorEntry> logged)
        {
            var failures = logged.Select(e => $"the game logged: {LogLines.Short(e.Message)}").ToList();
            string? skipped = null;
            string expected = Name(definition.Kind);
            if (definition.Guid == Guid.Empty && !definition.IsOverride)
                failures.Add("it has no GUID");
            else if (!game.Loaded)
                failures.Insert(0, definition.IsOverride ? "the definition it changes is not loaded" : "not loaded");
            else if (game.FromMod == false)
                failures.Insert(0, definition.IsOverride ? "the definition it changes is loaded, but without this change" : "the game has a definition with this GUID from another project, not from this mod");
            else if (definition.Kind != ModDefinitionKind.Other && game.Kind != expected)
                failures.Add($"the game loaded it as {game.Type}, not as {expected}");
            else if (_gone != null)
                skipped = _gone;
            else if (game.Kind == ModDefinitionKinds.Block && game.Placeable != true)
                skipped = $"loaded, not placed: {game.Note ?? "the game can't place it"}";
            else if (game.Kind is ModDefinitionKinds.Block or ModDefinitionKinds.Item)
                skipped = await StepAsync(failures, game).ConfigureAwait(false);
            if (game is { Loaded: true, FromMod: null })
                skipped ??= definition.IsOverride ? "loaded, but the game can't tell whether the change was applied" : "loaded, but the game can't tell whether it is from this mod";

            return new ModCheckEntry
            {
                Guid = definition.Guid,
                Name = game.Name ?? definition.DisplayName ?? Path.GetFileNameWithoutExtension(definition.File),
                Kind = game.Kind ?? expected,
                File = definition.File,
                Status = failures.Count > 0 ? ModCheckStatus.Failed : skipped != null ? ModCheckStatus.Skipped : ModCheckStatus.Passed,
                Reason = failures.Count > 0 ? LogLines.Join(failures) : skipped,
            };
        }

        private static bool IsWorldGone(Se2RpcException ex) => ex.Code is ErrorCodes.WorldChanged or ErrorCodes.NoWorldLoaded;

        /// <summary>Uses the block or item, and adds the errors about the mod logged meanwhile. Returns why it was skipped, or null.</summary>
        private async Task<string?> StepAsync(List<string> failures, CheckedDefinition game)
        {
            string? skipped = null;
            try
            {
                long mark = (await client.MarkAsync($"mod check: {game.Name}", ct).ConfigureAwait(false)).Mark;
                try
                {
                    if (game.Kind == ModDefinitionKinds.Block)
                        await BlockAsync(failures, game.Id).ConfigureAwait(false);
                    else
                        skipped = await ItemAsync(failures, game.Id).ConfigureAwait(false);
                }
                catch (Se2RpcException ex) when (!ex.IsUnreachable && !IsWorldGone(ex)) { failures.Add(LogLines.Short(ex.Message)); }
                await Task.Delay(options.LogDelay, ct).ConfigureAwait(false);
                ErrorsSinceResult errors = await client.GetErrorsAsync(mark, ct: ct).ConfigureAwait(false);
                foreach (string message in errors.Errors.Select(e => e.Message))
                {
                    string text = LogLines.Short(message);
                    bool known = _before.Contains(text);
                    if (_about.Of(message) != Blame.Mod)
                        (known ? _old : _new).Add(text);
                    else if (!known) // else it is in the result already
                        failures.Add($"the game logged: {text}");
                }
                if (errors.Dropped)
                    _new.Add("so many errors that some are gone");
            }
            catch (Se2RpcException ex) when (IsWorldGone(ex))
            {
                failures.Add($"the world was closed during this step: {ex.Message}");
                _gone = $"not checked: the world was closed at {game.Name}";
            }
            catch (Se2RpcException ex)
            {
                failures.Add($"the game stopped answering during this step: {ex.Message}");
                if (ex.IsUnreachable)
                    _gone = $"not checked: the game stopped answering at {game.Name}";
            }
            return skipped;
        }

        // ---- blocks ----

        private async Task BlockAsync(List<string> failures, string type)
        {
            // By name too: a call that ran out of time has made the grid, but not said its id.
            string name = $"mod check {_run} {++_grids}";
            string grid = $"name:{name}";
            bool late = false;
            try
            {
                Vec3 place = _place ??= await PlaceAsync().ConfigureAwait(false);
                var created = await client.CreateGridAsync(new GridCreateParams
                {
                    Block = type,
                    // The last one may take a tick to go away.
                    Position = place with { X = place.X + _grids % 20 * 50 },
                    Name = name,
                    Static = true,
                }, ct).ConfigureAwait(false);
                grid = created.Grids is [{ Id: { Length: > 0 } id }, ..] ? $"id:{id}" : grid;

                if (await WorkingAsync(grid).ConfigureAwait(false) is not { } block)
                {
                    failures.Add("placed, but the game took the block away again");
                    return;
                }
                if (block.Functional == false)
                    failures.Add("placed, but the block is not functional");
                if (block.BuildProgress < 1)
                    failures.Add(FormattableString.Invariant($"placed, but only built to {block.BuildProgress:P0}"));
                BlockRemoveResult removed = await client.RemoveBlockAsync(new BlockRef { Block = $"id:{block.Id}" }, ct).ConfigureAwait(false);
                if (!removed.Grid.Gone && removed.Grid.BlocksLeft > 0)
                    failures.Add("the block could not be removed");
            }
            catch (Exception ex) when (ex is OperationCanceledException or Se2RpcException { Code: ErrorCodes.EngineTimeout })
            {
                late = true;
                throw;
            }
            finally
            {
                await DeleteAsync(grid, late).ConfigureAwait(false);
            }
        }

        /// <summary>The grid's block once it works, or as it is when the time is up. Null when there is none.</summary>
        private async Task<BlockInfo?> WorkingAsync(string grid)
        {
            DateTime until = DateTime.UtcNow + options.BlockTimeout;
            while (true)
            {
                BlockInfo? block;
                try { block = (await client.ListBlocksAsync(new BlocksListParams { Grid = grid }, ct).ConfigureAwait(false)).Blocks.FirstOrDefault(); }
                catch (Se2RpcException ex) when (ex.Code == ErrorCodes.NotFound) { block = null; }
                if (block is { Functional: not false, BuildProgress: >= 1 } || DateTime.UtcNow >= until)
                    return block;
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
        }

        /// <summary>Also after a failure or a cancelled run. The last block's grid is usually gone by itself.</summary>
        /// <param name="late">A call was given up on, so the grid may still be on its way: look again for a while.</param>
        private async Task DeleteAsync(string grid, bool late)
        {
            for (int tries = late ? 10 : 1; tries > 0; tries--)
                try
                {
                    await client.DeleteEntityAsync(grid, CancellationToken.None).ConfigureAwait(false);
                    return;
                }
                catch (Se2RpcException ex) when (ex.Code == ErrorCodes.NotFound)
                {
                    if (tries > 1)
                        await Task.Delay(200, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Se2RpcException ex)
                {
                    // Gone with its world, or the player's now.
                    if (!ex.IsUnreachable && !IsWorldGone(ex))
                        _problems.Add($"The test grid {grid} could not be deleted: {LogLines.Short(ex.Message)}");
                    return;
                }
        }

        /// <summary>Straight up from the player, so no planet is in the way.</summary>
        private async Task<Vec3> PlaceAsync()
        {
            Vec3 player = (await client.GetPlayerAsync(ct).ConfigureAwait(false)).Character?.Position ?? Vec3.Zero;
            Vec3 up = new(0, 1, 0);
            try
            {
                EnvGravityResult gravity = await client.GetGravityAsync(new EnvPlaceParams { Point = player }, ct).ConfigureAwait(false);
                double strength = gravity.Gravity.DistanceTo(Vec3.Zero);
                if (strength > 0.001)
                    up = new(-gravity.Gravity.X / strength, -gravity.Gravity.Y / strength, -gravity.Gravity.Z / strength);
            }
            catch (Se2RpcException ex) when (!ex.IsUnreachable) { } // Then up is as good as any other direction.
            return new(player.X + up.X * Distance, player.Y + up.Y * Distance, player.Z + up.Z * Distance);
        }

        // ---- items ----

        private async Task<string?> ItemAsync(List<string> failures, string item)
        {
            var target = new InventoryTarget { Entity = Player };
            if ((await client.GetPlayerAsync(ct).ConfigureAwait(false)).Character == null)
                return "loaded, not put into an inventory: the player has no character right now";
            InventoryChange added = await client.AddItemsAsync(new InventoryAddParams { Target = target, Item = item, Amount = 1 }, ct).ConfigureAwait(false);
            if (added.Amount <= 0)
                return $"loaded, not put into an inventory: {added.Note ?? "the player's inventory took none"}";
            InventoryChange removed = await client.RemoveItemsAsync(new InventoryRemoveParams { Target = target, Item = item, Amount = added.Amount }, CancellationToken.None).ConfigureAwait(false);
            if (removed.Amount < added.Amount)
                failures.Add($"added, but not all of it could be removed again. {removed.Note}".TrimEnd());
            return null;
        }
    }
}
