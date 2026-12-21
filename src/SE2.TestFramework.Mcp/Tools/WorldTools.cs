using System.ComponentModel;
using ModelContextProtocol.Server;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Mcp.Tools;

public enum CatalogKind { Saves, Scenarios, Blueprints, Mods, Blocks, Items }

public enum SimAction { State, Pause, Resume, Step }

public enum WorldMode { Creative, Survival }

/// <summary>Worlds, the simulation, and what can be put into a world.</summary>
internal sealed class WorldTools(GameSession game)
{
    [McpServerTool(Name = "catalog", ReadOnly = true)]
    [Description("Lists what there is to use: saves and scenarios for world_load, blueprints for grid_spawn, content mods, block types for block_place, items for inventory_change.")]
    public async Task<string> Catalog(
        [Description("What to list")] CatalogKind kind,
        [Description("Only names with this text")] string? contains = null,
        [Description(Args.Limit)] int limit = 50,
        CancellationToken ct = default)
    {
        Args.Limited(limit);
        bool Match(params string?[] names) => string.IsNullOrEmpty(contains) || names.Any(n => n?.Contains(contains, StringComparison.OrdinalIgnoreCase) == true);
        using var client = game.Connect();
        switch (kind)
        {
            case CatalogKind.Saves:
                return Reply.List((await client.ListWorldsAsync(ct)).Saves, w => Match(w.Name, w.Key), limit);
            case CatalogKind.Scenarios:
                return Reply.List((await client.ListWorldsAsync(ct)).Scenarios, w => Match(w.Name, w.Key), limit);
            case CatalogKind.Blueprints:
                return Reply.List(await client.ListBlueprintsAsync(ct), b => Match(b.Name, b.Key), limit);
            case CatalogKind.Mods:
                var mods = await client.ListModsAsync(ct);
                var found = mods.Available.Where(m => Match(m.Name, m.Id, m.WorkshopId)).ToList();
                return Reply.Json(mods with { Available = [.. found.Take(limit)] }, Reply.More(Math.Min(found.Count, limit), found.Count));
            case CatalogKind.Blocks:
                var types = await client.ListBlockTypesAsync(contains, limit, ct);
                return Reply.Json(types, Reply.More(types.Types.Count, types.TotalMatched));
            default:
                var items = await client.ListItemTypesAsync(contains, limit, ct);
                return Reply.Json(items, Reply.More(items.Items.Count, items.TotalMatched));
        }
    }

    [McpServerTool(Name = "world_load", Destructive = false)]
    [Description("Loads a save, or a new throwaway world from a scenario, and waits for it (can take minutes). It never autosaves. A save loaded here is not protected like one the user opened: tools can change it, and world_unload or game_close lose its unsaved progress. Another world has to be unloaded first.")]
    public async Task<string> Load(
        [Description("Scenario key from catalog, e.g. EmptyWorld")] string? scenario = null,
        [Description("Or a save's key from catalog")] string? save = null,
        [Description("Mode of the whole world (default: as the world has it)")] WorldMode? mode = null,
        [Description("Mods to load instead of the world's own: ids or names from catalog. Empty list: none")] string[]? mods = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(scenario) == string.IsNullOrWhiteSpace(save))
            throw new ToolException("Give either a scenario or a save (catalog lists both).");
        using var client = game.Connect();
        return Reply.Json(string.IsNullOrWhiteSpace(scenario)
            ? await client.LoadWorldAsync(new WorldLoadParams { Save = save!, Mode = ModeName(mode), Mods = mods?.ToList() }, ct)
            : await client.CreateWorldAsync(new WorldCreateParams { Scenario = scenario, Mode = ModeName(mode), Mods = mods?.ToList() }, ct));
    }

    [McpServerTool(Name = "world_mode", Destructive = false, Idempotent = true)]
    [Description("Shows whether the whole world is creative or survival, or sets it. Setting is refused in a world the user opened, but not in a save loaded with world_load.")]
    public async Task<string> Mode([Description("Set this mode (leave out to only read)")] WorldMode? mode = null, CancellationToken ct = default)
    {
        using var client = game.Connect();
        return Reply.Json(await client.WorldModeAsync(ModeName(mode), force: false, ct));
    }

    [McpServerTool(Name = "world_unload", Destructive = true, Idempotent = true)]
    [Description("Back to the main menu, without saving. Refused in a world the user opened. A save loaded with world_load loses its unsaved progress.")]
    public async Task<string> Unload(CancellationToken ct)
    {
        using var client = game.Connect();
        return Reply.Json(await client.UnloadWorldAsync(force: false, ct));
    }

    [McpServerTool(Name = "sim", Destructive = false)]
    [Description("Shows, pauses, resumes or steps the simulation (60 ticks a second).")]
    public async Task<string> Sim(
        [Description("Default state, which only reads. step needs a paused game")] SimAction action = SimAction.State,
        [Description("Ticks to step (default 1, at most 3600)")] int? frames = null,
        CancellationToken ct = default)
    {
        if (frames != null && action != SimAction.Step)
            throw new ToolException("frames only goes with step.");
        if (frames is < 1 or > SimStepParams.MaxFrames)
            throw new ToolException($"frames must be 1 to {SimStepParams.MaxFrames}.");
        using var client = game.Connect();
        return Reply.Json(await (action switch
        {
            SimAction.Pause => client.PauseAsync(ct),
            SimAction.Resume => client.ResumeAsync(ct),
            SimAction.Step => client.StepAsync(frames ?? 1, ct),
            _ => client.GetSimStateAsync(ct),
        }));
    }

    private static string? ModeName(WorldMode? mode) => mode?.ToString().ToLowerInvariant();
}
