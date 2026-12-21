using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Resources;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Localization;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Agent.Game;

/// <summary>
/// Blocks, their settings, and a grid's power. Everything here runs on the server tick.
/// Verified against 4.1.1.97 by decompile:
///   CubeGridComponent.CubeBlockStorage.GetAllCubeBlocks() (nulls for removed blocks), TryGetCubeBlock(cell)
///   FunctionalBlockComponent.DisplayName (Init falls back to the type name), PowerableBlockComponent.Enabled:
///   sync properties, so setting them on the server runs their handlers and replicates
///   SetGridPower switches this grid only. ResourceDistributorComponent.TryGetResourceStats already counts in the attached
///   grids that share the resource
/// </summary>
internal static class Blocks
{
    private const int MaxListedInError = 10;

    // ---------------- finding ----------------

    public static CubeGridComponent Grid(Session server, string selector)
    {
        Entity e = World.ResolveOrThrow(server, selector);
        return World.Find<CubeGridComponent>(e)
            ?? throw new RpcException(ErrorCodes.InvalidParams, $"{selector} is not a grid.");
    }

    private static List<CubeBlockComponent> BlocksOf(CubeGridComponent grid)
    {
        var blocks = new List<CubeBlockComponent>();
        foreach (CubeBlockComponent? b in grid.CubeBlockStorage.GetAllCubeBlocks())
            if (b != null)
                blocks.Add(b);
        return blocks;
    }

    public static CubeBlockComponent Resolve(Session server, BlockRef r)
    {
        if (!string.IsNullOrWhiteSpace(r.Block))
            return World.Find<CubeBlockComponent>(World.ResolveOrThrow(server, r.Block))
                ?? throw new RpcException(ErrorCodes.InvalidParams, $"{r.Block} is not a block.");

        CubeGridComponent grid = Grid(server, r.Grid!);
        if (r.Cell is { } c)
            return grid.CubeBlockStorage.TryGetCubeBlock(new Vector3I(c[0], c[1], c[2]))
                ?? throw new RpcException(ErrorCodes.NotFound, $"No block at cell {string.Join(',', c)} of {r.Grid}.");

        var matches = BlocksOf(grid).Where(b => PlainText.SameName(NameOf(b), r.Name)).ToList();
        if (matches.Count == 1)
            return matches[0];
        if (matches.Count == 0)
            throw new RpcException(ErrorCodes.NotFound, $"No block named '{r.Name}' on {r.Grid}. {Methods.BlocksList} shows the names.");
        string some = string.Join("; ", matches.Take(MaxListedInError).Select(b => $"{b.Entity.DEntity} at {string.Join(',', CellOf(b))}"));
        throw new RpcException(ErrorCodes.InvalidParams,
            $"{matches.Count} blocks are named '{r.Name}': {some}{(matches.Count > MaxListedInError ? "; ..." : "")}. Use an entity id or a cell.");
    }

    public static CubeBlockComponent StillThere(Session server, Entity block) =>
        (World.InScene(server, block) ? World.Find<CubeBlockComponent>(block) : null)
            ?? throw new RpcException(ErrorCodes.NotFound, "The change was made, but the block is gone now.");

    // ---------------- reading ----------------

    /// <summary>No time budget: only blocks inside the limit are described, the rest are just matched and counted.</summary>
    public static BlocksListResult List(Session server, BlocksListParams p)
    {
        CubeGridComponent grid = Grid(server, p.Grid);
        var typeMatches = new Dictionary<CubeBlockDefinition, bool>(ReferenceEqualityComparer.Instance);
        var found = new List<BlockInfo>();
        int total = 0;
        foreach (CubeBlockComponent b in BlocksOf(grid))
        {
            if (!string.IsNullOrEmpty(p.TypeContains))
            {
                if (!typeMatches.TryGetValue(b.Definition, out bool match))
                    typeMatches[b.Definition] = match = Contains(TypeNameOf(b), p.TypeContains) || Contains(b.Definition.DebugNameShort, p.TypeContains);
                if (!match)
                    continue;
            }
            if (!string.IsNullOrEmpty(p.NameContains) && !Contains(NameOf(b), p.NameContains))
                continue;
            if (++total <= p.Limit)
                found.Add(Describe(b));
        }
        return new BlocksListResult
        {
            GridId = grid.Entity.DEntity.ToString(),
            GridName = World.NameOf(grid.Entity),
            Blocks = found,
            TotalMatched = total,
            Truncated = total > found.Count,
        };
    }

    private static bool Contains(string? text, string part) => PlainText.HasPart(text, part);

    public static string TypeNameOf(CubeBlockComponent b) => b.Definition.LocalizableBlockTypeDisplayName.ToString().Plain();
    private static string? NameOf(CubeBlockComponent b) => (b as FunctionalBlockComponent)?.DisplayName.ToString().Plain();

    private static int[] CellOf(CubeBlockComponent b)
    {
        Vector3I c = b.GetFirstOccupiedCell();
        return [c.X, c.Y, c.Z];
    }

    private static BlockInfo Describe(CubeBlockComponent b)
    {
        var functional = b as FunctionalBlockComponent;
        return new BlockInfo
        {
            Id = b.Entity.DEntity.ToString(),
            TypeName = TypeNameOf(b),
            TypeId = b.Definition.DebugNameShort,
            CustomName = NameOf(b),
            Cell = CellOf(b),
            Health = b.HealthIntegrity,
            MaxHealth = b.Definition.MaxHealth,
            BuildProgress = b.BuildProgress,
            Functional = functional?.Functional,
            Working = functional?.Working,
            Enabled = (b as PowerableBlockComponent)?.Enabled,
        };
    }

    public static BlockDetails Details(CubeBlockComponent b)
    {
        BlockInfo i = Describe(b);
        return new BlockDetails
        {
            Id = i.Id,
            TypeName = i.TypeName,
            TypeId = i.TypeId,
            CustomName = i.CustomName,
            Cell = i.Cell,
            Health = i.Health,
            MaxHealth = i.MaxHealth,
            BuildProgress = i.BuildProgress,
            Functional = i.Functional,
            Working = i.Working,
            Enabled = i.Enabled,
            GridId = b.Grid?.Entity.DEntity.ToString() ?? "",
            Settings = SettingsOf(b.Entity).Select(s => new BlockSetting
            {
                Name = s.Name,
                Type = TypeLabel(s.Property.PropertyType),
                Value = Read(s),
                Writable = SettingValues.IsWritable(s.Property),
                Allowed = SettingValues.AllowedNames(s.Property.PropertyType),
            }).ToList(),
        };
    }

    // ---------------- settings ----------------

    private sealed record Setting(string Name, Component Component, PropertyInfo Property);

    private static readonly ConcurrentDictionary<Type, List<PropertyInfo>> SettableByType = new();

    private static List<Setting> SettingsOf(Entity block)
    {
        var settings = new List<Setting>();
        var seen = new Dictionary<string, int>();
        foreach (Component c in block.Components)
        {
            string name = c.GetType().Name;
            int n = seen[name] = seen.GetValueOrDefault(name) + 1;
            if (n > 1)
                name += $"#{n}"; // a block can have several of one component
            foreach (PropertyInfo p in SettableByType.GetOrAdd(c.GetType(), t => SettingValues.Settable(t, IsSettingType)))
                settings.Add(new Setting($"{name}.{p.Name}", c, p));
        }
        return settings;
    }

    private static bool IsSettingType(Type t) =>
        SettingValues.IsSimple(t) || t == typeof(LocalizableText) || t == typeof(FixedPoint);

    private static string TypeLabel(Type t) =>
        t == typeof(LocalizableText) ? "string" : t == typeof(FixedPoint) ? "decimal" : SettingValues.TypeName(t);

    private static object? Read(Setting s)
    {
        object? value;
        try { value = s.Property.GetValue(s.Component); }
        catch (TargetInvocationException) { return null; }
        return value switch
        {
            LocalizableText text => text.ToString(),
            FixedPoint number => (decimal)number,
            _ => SettingValues.ToWire(value),
        };
    }

    private static object? ConvertValue(JsonElement? value, Type target)
    {
        if (target == typeof(LocalizableText))
            return new LocalizableText((string)SettingValues.Convert(value, typeof(string))!);
        if (target == typeof(FixedPoint))
            return (FixedPoint)SettingValues.ConvertFixedPoint(value);
        return SettingValues.Convert(value, target);
    }

    /// <summary>Checks everything first, so a bad value changes nothing.</summary>
    public static void Set(CubeBlockComponent block, BlockSetParams p)
    {
        if (p.Enabled != null && block is not PowerableBlockComponent)
            throw new RpcException(ErrorCodes.InvalidParams, $"{TypeNameOf(block)} has no on/off switch. Nothing was changed.");
        if (p.CustomName != null && block is not FunctionalBlockComponent)
            throw new RpcException(ErrorCodes.InvalidParams, $"{TypeNameOf(block)} can't be renamed. Nothing was changed.");

        var changes = new List<(Setting Setting, object? Value)>();
        if (p.Settings is { Count: > 0 })
        {
            var writable = SettingsOf(block.Entity).Where(s => SettingValues.IsWritable(s.Property)).ToDictionary(s => s.Name);
            foreach (var (wanted, raw) in p.Settings)
            {
                try
                {
                    Setting s = writable[SettingValues.ResolveName(writable.Keys, wanted)];
                    if (changes.Any(c => c.Setting.Name == s.Name))
                        throw new FormatException("Given twice.");
                    changes.Add((s, ConvertValue(raw as JsonElement?, s.Property.PropertyType)));
                }
                catch (FormatException ex)
                {
                    throw new RpcException(ErrorCodes.InvalidParams, $"{wanted}: {ex.Message} Nothing was changed.");
                }
            }
        }

        if (p.CustomName != null)
            ((FunctionalBlockComponent)block).DisplayName = p.CustomName;
        if (p.Enabled is { } on)
            ((PowerableBlockComponent)block).Enabled = on;
        foreach (var (s, value) in changes)
        {
            try { s.Property.SetValue(s.Component, value); }
            catch (TargetInvocationException ex)
            {
                throw new RpcException(ErrorCodes.InternalError,
                    $"The game failed while setting {s.Name}: {ex.InnerException?.Message} Changes given before it were already made.");
            }
        }
    }

    // ---------------- power ----------------

    public static void SwitchGrid(Session server, string selector, bool on) => Grid(server, selector).SetGridPower(on);

    public static GridPowerResult Power(Session server, string selector)
    {
        CubeGridComponent grid = Grid(server, selector);
        var distributor = World.Find<ResourceDistributorComponent>(grid.Entity)
            ?? throw new RpcException(ErrorCodes.NotFound, $"{selector} has no resource system.");
        // The game already counts linked grids into each grid's own numbers, so adding up the ship would count them twice.
        var totals = new List<ResourceTotal>();
        foreach (ResourceTypeDefinition type in Singleton<DefinitionManager>.Instance.GetDefinitionsOfType<ResourceTypeDefinition>())
        {
            StringId name = type.Name;
            if (distributor.TryGetResourceStats(name) is { } stats)
                totals.Add(new ResourceTotal
                {
                    Resource = name.String,
                    Available = (double)stats.AvailableResources,
                    Consumed = (double)stats.ConsumedResources,
                });
        }

        var storage = new List<ResourceStorage>();
        foreach (Entity g in grid.GetAllGridsInShip())
        {
            if (World.Find<CubeGridComponent>(g) is not { } part)
                continue;
            foreach (CubeBlockComponent b in BlocksOf(part))
                foreach (Component c in b.Entity.Components)
                    if (c is ResourceContainerComponent container)
                        storage.Add(DescribeStorage(b, container));
        }

        return new GridPowerResult
        {
            GridId = grid.Entity.DEntity.ToString(),
            GridName = World.NameOf(grid.Entity),
            On = grid.GridIsTurnedOn,
            Resources = totals.OrderBy(t => t.Resource, StringComparer.Ordinal).ToList(),
            Storage = storage,
        };
    }

    private static ResourceStorage DescribeStorage(CubeBlockComponent b, ResourceContainerComponent c) => new()
    {
        BlockId = b.Entity.DEntity.ToString(),
        GridId = b.Grid?.Entity.DEntity.ToString() ?? "",
        TypeName = TypeNameOf(b),
        CustomName = NameOf(b),
        Resource = c.ResourceType.Name.TextId.String, // the same key the totals use
        Charge = (double)c.CurrentChargeValue,
        MaxCharge = (double)c.MaxChargeValue,
        Level = (double)c.CurrentChargeLevel,
        Flow = (double)c.CurrentChargeFlowRate,
        Mode = c.Mode.ToString(),
    };
}
