using System.Globalization;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production.ItemConverters;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Inventories;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using SE2.TestFramework.Protocol;
using InventoryDataExtensions = Keen.Game2.Simulation.WorldObjects.Items.InventoryDataExtensions;
using KeenTask = Keen.VRage.Library.Threading.Task;
using Route = (Keen.Game2.Simulation.WorldObjects.Items.InventoryComponent From, Keen.Game2.Simulation.WorldObjects.Items.InventoryComponent To);
using static Keen.VRage.Library.Threading.TaskExtensions;

namespace SE2.TestFramework.Agent.Game;

/// <summary>
/// Items and inventories. Runs on the server tick. Verified against 4.1.1.97 by decompile:
///   InventoryComponent sits on the block's or character's own entity, several per entity. A character has five
///   (PrefabCharacterServer.def): main, consumables (5 stacks at most), block schematics, datapads, quest items.
///   ItemConverterComponent.InputInventory / OutputInventory (production blocks)
///   AddItemByDef and RemoveItemByIndex round whole-only items down; adding checks the filter, mass and stack slots
/// The game's own TransferByDef is not used: it takes the items out first and loses them when the target has
/// no free stack slot, and it puts unstackable items in the wrong place in an entity's second inventory.
/// </summary>
internal static class Inventories
{
    /// <summary>Unstackable items each take a slot, and the game inserts them one by one inside the tick.</summary>
    private const int MaxUnstackable = 1000;
    private static readonly TimeSpan ConveyorTimeout = TimeSpan.FromSeconds(10);

    /// <summary>An entity and its inventories in index order (or just the one asked for).</summary>
    private sealed record Holder(Entity Entity, List<InventoryComponent> Inventories);

    // ---------------- items ----------------

    private static List<(ItemDefinition Definition, ItemType Type)> Catalogue()
    {
        var all = new List<(ItemDefinition, ItemType)>();
        foreach (ItemDefinition d in Singleton<DefinitionManager>.Instance.GetDefinitionsOfTypeAndDescendants<ItemDefinition>())
            all.Add((d, new ItemType
            {
                Id = d.Guid.ToString(),
                Name = d.DebugNameShort,
                DisplayName = d.DisplayName.EvaluateText().Plain(),
                Mass = (double)d.MassPerUnit,
                WholeOnly = !d.IsStackable || !d.IsDivisible,
            }));
        return all;
    }

    public static ItemsTypesResult Types(ItemsTypesParams p)
    {
        var matches = Catalogue().Select(c => c.Type).Where(t => ItemNames.Matches(t, p.NameContains))
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
        return new ItemsTypesResult
        {
            Items = matches.Take(p.Limit).ToList(),
            TotalMatched = matches.Count,
            Truncated = matches.Count > p.Limit,
        };
    }

    private static ItemDefinition Item(string wanted)
    {
        var all = Catalogue();
        try
        {
            ItemType found = ItemNames.Resolve(all.Select(c => c.Type).ToList(), wanted);
            return all.First(c => c.Type.Id == found.Id).Definition;
        }
        catch (FormatException ex) { throw new RpcException(ErrorCodes.InvalidParams, ex.Message); }
    }

    // ---------------- finding and reading ----------------

    private static Holder Resolve(Session server, InventoryTarget t)
    {
        Entity e = string.IsNullOrWhiteSpace(t.Entity) ? Blocks.Resolve(server, t).Entity : World.ResolveOrThrow(server, t.Entity);
        if (World.IsGrid(e))
            throw new RpcException(ErrorCodes.InvalidParams, $"{t.Entity} is a grid. Name one of its blocks, by cell or name.");
        var all = new List<InventoryComponent>();
        foreach (Component c in e.Components)
            if (c is InventoryComponent inventory)
                all.Add(inventory);
        if (all.Count == 0)
            throw new RpcException(ErrorCodes.InvalidParams, $"{NameOf(e) ?? e.DEntity.ToString()} has no inventory.");
        all.Sort((a, b) => a.InventoryIndex.CompareTo(b.InventoryIndex));
        if (t.Index is { } index)
            all = [all.Find(i => i.InventoryIndex == index)
                ?? throw new RpcException(ErrorCodes.NotFound, $"No inventory {index} there. It has: {string.Join(", ", all.Select(i => i.InventoryIndex))}.")];
        return new Holder(e, all);
    }

    private static string? NameOf(Entity e) => World.Find<CubeBlockComponent>(e) switch
    {
        FunctionalBlockComponent f => f.DisplayName.ToString().Plain(),
        { } b => Blocks.TypeNameOf(b),
        null => World.NameOf(e),
    };

    private static string? RoleOf(InventoryComponent inventory)
    {
        foreach (Component c in inventory.Entity.Components)
            if (c is ItemConverterComponent converter)
            {
                if (ReferenceEquals(converter.InputInventory, inventory))
                    return "input";
                if (ReferenceEquals(converter.OutputInventory, inventory))
                    return "output";
            }
        return null;
    }

    public static InventoryContents Get(Session server, InventoryTarget t) => Describe(Resolve(server, t));

    private static InventoryContents Describe(Holder holder) => new()
    {
        TargetId = holder.Entity.DEntity.ToString(),
        TargetName = NameOf(holder.Entity),
        Inventories = holder.Inventories.Select(Describe).ToList(),
    };

    private static InventoryInfo Describe(InventoryComponent i)
    {
        var (max, current) = i.Mass;
        return new InventoryInfo
        {
            Index = i.InventoryIndex,
            Name = i.Definition.InventoryName?.EvaluateText().Plain().Replace("{Entity}", NameOf(i.Entity) ?? "?"), // the game's UI fills in the owner
            Role = RoleOf(i),
            Mass = (double)current,
            MaxMass = (double)max,
            Fill = max > 0 ? (double)i.GetFillRatio() : 0, // the game divides by the maximum
            MaxStacks = i.Definition.MaxStacks,
            Items = i.Items.ToArray().Select(s => Count(s.Definition, s.Amount)).ToList(),
        };
    }

    private static ItemCount Count(ItemDefinition d, FixedPoint amount) => new()
    {
        Id = d.Guid.ToString(),
        Name = d.DebugNameShort,
        DisplayName = d.DisplayName.EvaluateText().Plain(),
        Amount = (double)amount,
    };

    private static List<ItemCount> Counts(ItemDefinition d, FixedPoint amount) => amount > 0 ? [Count(d, amount)] : [];

    private static FixedPoint Total(IEnumerable<InventoryComponent> inventories, ItemDefinition item) =>
        Sum(inventories.Select(i => i.CountItem(item)));

    private static FixedPoint Sum(IEnumerable<FixedPoint> amounts) => amounts.Aggregate((FixedPoint)0, (sum, a) => sum + a);

    // ---------------- how much fits ----------------

    /// <summary>
    /// The inventories an item can go into. Production outputs only when named by index, or when nothing else
    /// takes the item: ore put in a refinery belongs in its input.
    /// </summary>
    private static List<InventoryComponent> Accepting(List<InventoryComponent> inventories, ItemDefinition item)
    {
        var accepting = inventories.Where(i => item.CanFitInventoryFilter(i)).ToList();
        var inputs = accepting.Where(i => RoleOf(i) != "output").ToList();
        return inputs.Count > 0 ? inputs : accepting;
    }

    /// <summary>How much of <paramref name="want"/> fits now, by the game's own rules, and what stops the rest.</summary>
    private static (FixedPoint Room, string? Limit) RoomFor(InventoryComponent to, ItemDefinition item, FixedPoint want)
    {
        var (max, current) = to.Mass;
        FixedPoint room = item.MassPerUnit > 0 ? FixedPoint.Min(want, FixedPoint.Divide(max - current, item.MassPerUnit)) : want;
        room = FixedPoint.Max(InventoryDataExtensions.GetCorrectedItemAmount(room, item), 0);
        string? limit = room < want ? $"inventory {to.InventoryIndex} can't carry more mass" : null;

        if (to.Definition.MaxStacks is { } slots && !(item.IsStackable && to.HasItem(item)))
        {
            int free = Math.Max(0, slots - to.Items.Length);
            FixedPoint bySlots = !item.IsStackable ? FixedPoint.Min(room, free) : free > 0 ? room : 0;
            if (bySlots < room)
                return (bySlots, $"inventory {to.InventoryIndex} has no free stack slot left (it has {slots})");
        }
        return (room, limit);
    }

    /// <summary>Rounded down for whole-only items, with the reason when that changed it.</summary>
    private static (FixedPoint Want, string? Reason) Whole(FixedPoint asked, ItemDefinition item)
    {
        FixedPoint want = InventoryDataExtensions.GetCorrectedItemAmount(asked, item);
        return (want, want < asked ? "this item only comes in whole units" : null);
    }

    private static string Unit(FixedPoint amount) => ((decimal)amount).ToString("0.######", CultureInfo.InvariantCulture);

    private static string? Note(IEnumerable<string?> reasons)
    {
        string text = string.Join("; ", reasons.Where(r => r != null).Distinct());
        return text.Length > 0 ? char.ToUpperInvariant(text[0]) + text[1..] + "." : null;
    }

    private static RpcException Refused(string verb, FixedPoint possible, FixedPoint asked, string? note) =>
        new(ErrorCodes.InvalidParams, $"Only {Unit(possible)} of {Unit(asked)} can be {verb}. {note} Nothing was changed.");

    // ---------------- add ----------------

    public static InventoryChange Add(Session server, InventoryAddParams p)
    {
        Holder target = Resolve(server, p.Target);
        ItemDefinition item = Item(p.Item);
        var asked = (FixedPoint)p.Amount;
        var (want, whole) = Whole(asked, item);
        if (!item.IsStackable && want > MaxUnstackable)
            throw new RpcException(ErrorCodes.InvalidParams, $"This item does not stack: add at most {MaxUnstackable} at a time.");

        var reasons = new List<string?> { whole };
        var plan = new List<(InventoryComponent To, FixedPoint Amount)>();
        FixedPoint total = 0;
        var accepting = Accepting(target.Inventories, item);
        if (accepting.Count == 0)
            reasons.Add("no inventory there accepts this item");
        foreach (InventoryComponent to in accepting)
        {
            if (total >= want)
                break;
            var (room, limit) = RoomFor(to, item, want - total);
            reasons.Add(limit);
            if (room > 0)
                plan.Add((to, room));
            total += room;
        }
        string? note = total < asked ? Note(reasons) : null;
        if (p.AllOrNothing && total < asked)
            throw Refused("added", total, asked, note);

        FixedPoint added = 0;
        foreach (var (to, amount) in plan)
            added += to.AddItemByDef(item, null, amount, allowPartial: true);
        return new InventoryChange
        {
            Items = Counts(item, added),
            Amount = (double)added,
            Requested = p.Amount,
            Note = added < total ? "The game accepted less than its limits allow." : note,
            To = Describe(target),
        };
    }

    // ---------------- remove ----------------

    public static InventoryChange Remove(Session server, InventoryRemoveParams p)
    {
        Holder target = Resolve(server, p.Target);
        if (p.Everything)
            return RemoveEverything(target);

        ItemDefinition item = Item(p.Item!);
        FixedPoint there = Total(target.Inventories, item);
        FixedPoint asked = p.Amount is { } n ? (FixedPoint)n : there;
        var (want, whole) = Whole(asked, item);
        FixedPoint possible = FixedPoint.Min(want, there);
        bool shortfall = possible < asked || there == 0;
        string? note = shortfall ? Note([whole, there < want || there == 0 ? $"the target had {Unit(there)}" : null]) : null;
        if (p.AllOrNothing && shortfall)
            throw Refused("removed", possible, asked, note);

        FixedPoint removed = 0;
        foreach (InventoryComponent from in target.Inventories)
            Take(from, item, possible - removed, stack => { removed += stack.Amount; return true; });
        return new InventoryChange
        {
            Items = Counts(item, removed),
            Amount = (double)removed,
            Requested = p.Amount,
            Note = note,
            From = Describe(target),
        };
    }

    private static InventoryChange RemoveEverything(Holder target)
    {
        var removed = target.Inventories.SelectMany(i => i.Items.ToArray()).GroupBy(s => s.Definition)
            .Select(g => Count(g.Key, Sum(g.Select(s => s.Amount)))).ToList();
        foreach (InventoryComponent i in target.Inventories)
            i.RemoveAllItems();
        return new InventoryChange { Items = removed, Amount = removed.Sum(i => i.Amount), From = Describe(target) };
    }

    /// <summary>
    /// Takes items out stack by stack, last first, and hands each piece (with its own state, such as ammo) to
    /// <paramref name="use"/>, which returns false to stop. RemoveItemByDef skips stacks whose state differs.
    /// </summary>
    private static void Take(InventoryComponent from, ItemDefinition item, FixedPoint amount, Func<ItemStack, bool> use)
    {
        for (int i = from.Items.Length - 1; i >= 0 && amount > 0; i--)
        {
            ItemStack stack = from.Items[i];
            if (stack.Definition != item || from.RemoveItemByIndex(i, FixedPoint.Min(amount, stack.Amount)) is not { } taken || taken.Amount <= 0)
                continue;
            amount -= taken.Amount;
            if (!use(taken))
                return;
        }
    }

    // ---------------- move ----------------

    /// <summary>Every pair of inventories the item could move between, before looking at conveyors.</summary>
    private static List<Route> Routes(Holder from, Holder to, InventoryMoveParams p, ItemDefinition item)
    {
        if (ReferenceEquals(from.Entity, to.Entity) && (p.From.Index == null || p.To.Index == null || p.From.Index == p.To.Index))
            throw new RpcException(ErrorCodes.InvalidParams, "From and to are the same target: give two different inventory indexes.");
        var targets = Accepting(to.Inventories, item);
        return from.Inventories.Where(f => f.HasItem(item)).SelectMany(f => targets.Select(t => (f, t))).ToList();
    }

    /// <summary>Any thread. The routes that conveyors connect and let the item through.</summary>
    public static async Task<HashSet<Route>> ConnectedAsync(InventoryMoveParams p)
    {
        var done = new TaskCompletionSource<HashSet<Route>>(TaskCreationOptions.RunContinuationsAsynchronously);
        await Dispatch.OnServerTick(() =>
        {
            Session server = Sessions.Server ?? throw new RpcException(ErrorCodes.NoWorldLoaded, "No server session.");
            ItemDefinition item = Item(p.Item);
            CheckKeen(Routes(Resolve(server, p.From), Resolve(server, p.To), p, item), item, server.Lifetime, done).SkipWait();
            return true;
        });
        return await Blueprints.WithTimeout(done.Task, "checking the conveyors", ConveyorTimeout);
    }

    /// <summary>Only looks. The move itself is a later server tick, so a late answer can't move anything.</summary>
    private static async KeenTask CheckKeen(List<Route> routes, ItemDefinition item, object lifetime, TaskCompletionSource<HashSet<Route>> done)
    {
        try
        {
            await KeenTask.SetLifetime(lifetime);
            var connected = new HashSet<Route>();
            foreach (Route r in routes)
                if (await InventorySystemComponent.AreConnectedAsync(r.From, r.To, item))
                    connected.Add(r);
            done.TrySetResult(connected);
        }
        catch (Exception ex)
        {
            done.TrySetException(new RpcException(ErrorCodes.InternalError, $"Checking the conveyors failed: {ex.Message} Nothing was changed."));
        }
    }

    /// <summary>
    /// Plans the whole move first, so nothing is taken out that has no place to go.
    /// <paramref name="connected"/> is null when conveyors don't matter.
    /// </summary>
    public static InventoryChange Move(Session server, InventoryMoveParams p, HashSet<Route>? connected)
    {
        Holder from = Resolve(server, p.From), to = Resolve(server, p.To);
        ItemDefinition item = Item(p.Item);
        var routes = Routes(from, to, p, item);
        FixedPoint there = Total(from.Inventories, item);
        FixedPoint asked = p.Amount is { } n ? (FixedPoint)n : there;
        var (want, whole) = Whole(asked, item);

        var reasons = new List<string?> { whole, there < want || there == 0 ? $"the source had {Unit(there)}" : null };
        if (there > 0 && routes.Count == 0)
            reasons.Add("no inventory in the target accepts this item");
        if (connected != null && routes.RemoveAll(r => !connected.Contains(r)) > 0)
            reasons.Add(routes.Count == 0 ? "no conveyors that let this item through connect them" : "conveyors connect only some of the inventories");

        var plan = new List<(Route Route, FixedPoint Amount)>();
        FixedPoint total = 0;
        foreach (Route r in routes)
        {
            if (total >= want)
                break;
            FixedPoint left = r.From.CountItem(item) - Sum(plan.Where(x => ReferenceEquals(x.Route.From, r.From)).Select(x => x.Amount));
            FixedPoint coming = Sum(plan.Where(x => ReferenceEquals(x.Route.To, r.To)).Select(x => x.Amount));
            FixedPoint wanted = FixedPoint.Min(left, want - total);
            if (wanted <= 0)
                continue;
            var (room, limit) = RoomFor(r.To, item, coming + wanted);
            reasons.Add(limit);
            FixedPoint amount = room - coming;
            if (amount <= 0)
                continue;
            plan.Add((r, amount));
            total += amount;
        }
        bool shortfall = total < asked || there == 0;
        string? note = shortfall ? Note(reasons) : null;
        if (p.AllOrNothing && shortfall)
            throw Refused("moved", total, asked, note);

        FixedPoint moved = 0, lost = 0;
        foreach (var (r, amount) in plan)
            Take(r.From, item, amount, taken =>
            {
                FixedPoint put = r.To.AddItemByDef(taken, null, allowPartial: true);
                moved += put;
                if (put >= taken.Amount)
                    return true;
                // Give back the rest.
                lost += taken.Amount - put - r.From.AddItemByDef(new ItemStack(item, taken.Amount - put, taken.MetaData), null, allowPartial: true);
                return false;
            });
        if (lost > 0)
            throw new RpcException(ErrorCodes.InternalError, $"Moved {Unit(moved)}, but {Unit(lost)} fit in neither inventory and are lost.");
        return new InventoryChange
        {
            Items = Counts(item, moved),
            Amount = (double)moved,
            Requested = p.Amount,
            Note = moved < total ? "The game accepted less than its limits allow." : note,
            From = Describe(from),
            To = Describe(to),
        };
    }
}
