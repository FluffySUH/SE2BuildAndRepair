using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.Permissions;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production.ItemConverters;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Conveyors;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using SE2Core;

namespace SE2BuildAndRepair.Game;

/// <summary>One component there isn't enough of, and how much of it has already been ordered.</summary>
internal sealed record Shortage(ItemDefinition Item, FixedPoint Missing, FixedPoint Ordered);

/// <summary>
/// What a welder can get through its conveyors: parts in storage and machines that can make more.
/// Server scene tick only, and only for one look: the network may be different on the next tick.
/// </summary>
internal sealed class Supply
{
    private readonly PermissionsSessionComponent _permissions;
    private readonly IdentityId _owner;
    private readonly InventoryComponent _welder;
    private readonly Dictionary<ItemDefinition, List<InventoryComponent>> _storage = new();
    private List<ItemConverterComponent>? _found;
    private readonly Dictionary<ItemDefinition, double> _stock = new();

    private Supply(PermissionsSessionComponent permissions, IdentityId owner, InventoryComponent welder)
    {
        _permissions = permissions;
        _owner = owner;
        _welder = welder;
    }

    private List<ItemConverterComponent> Machines => _found ??= Reachable(null).Select(MachineOf).OfType<ItemConverterComponent>().Distinct().ToList();

    public InventoryComponent Welder => _welder;

    public float WelderFill => Fill(_welder);

    /// <summary>How full an inventory is, from 0 to 1.</summary>
    public static float Fill(InventoryComponent inventory) => inventory.Mass.Max > 0 ? (float)(double)(inventory.Mass.Current / inventory.Mass.Max) : 0;

    public static IEnumerable<ItemDefinition> ContentsOf(InventoryComponent inventory)
    {
        var items = new List<ItemDefinition>();
        foreach (var stack in inventory.Items)
            if (stack.Definition != null && stack.Amount > 0)
                items.Add(stack.Definition);
        return items;
    }

    public static Supply? Of(Session server, IdentityId owner, InventoryComponent? welder)
    {
        var permissions = server.SessionComponents.TryGet<PermissionsSessionComponent>();
        return permissions == null || welder == null ? null : new Supply(permissions, owner, welder);
    }

    /// <summary>What is neither in the welder nor in storage, largest amount first.</summary>
    public List<Shortage> ShortagesOf(IReadOnlyDictionary<ItemDefinition, FixedPoint> needed) =>
        needed.Select(n => (Item: n.Key, Missing: (FixedPoint)((double)n.Value - InStock(n.Key))))
            .Where(n => n.Missing > 0).OrderByDescending(n => (double)n.Missing)
            .Select(n => new Shortage(n.Item, n.Missing, Ordered(n.Item))).ToList();

    /// <summary>Queues what is missing on the connected machines and says what came of it.</summary>
    public string Order(IReadOnlyDictionary<ItemDefinition, FixedPoint> needed)
    {
        if (Machines.Count == 0)
            return "No crafting machines are connected to this welder.";
        var orders = CraftMath.Solve(needed.ToDictionary(n => n.Key, n => (double)n.Value), InStock, item => (double)Ordered(item), StillConsumed,
            item => Machines.Where(IsRunning).Select(m => RecipeFor(m, item)).FirstOrDefault(r => r != null) is { } recipe
                ? new CraftMath.Recipe<ItemDefinition>((double)OutputOf(recipe, item), recipe.Inputs.Select(i => (i.Item, (double)i.Amount)).ToList())
                : null);
        if (orders.Count == 0)
            return "Everything is already in storage or being made.";

        var queued = new List<string>();
        var impossible = new List<string>();
        foreach (var (item, amount) in orders)
        {
            var missing = (FixedPoint)amount;
            var able = Machines.Select(m => (Machine: m, Recipe: RecipeFor(m, item)))
                .Where(x => x.Recipe != null && IsRunning(x.Machine))
                .OrderBy(x => x.Machine.Data.Get<ItemConverterComponent.ConversionQueueData>().ConversionQueue.Count).ToList();
            FixedPoint ordered = 0;
            for (int i = 0; i < able.Count && ordered < missing; i++)
            {
                // Split what's left evenly over the machines that haven't been asked yet.
                var perRun = OutputOf(able[i].Recipe!, item);
                int runs = (int)FixedPoint.Ceiling((missing - ordered) / (able.Count - i) / perRun);
                if (runs > 0 && able[i].Machine.TryEnqueueRecipe(able[i].Recipe!, runs))
                    ordered += perRun * runs;
            }
            if (ordered > 0)
                queued.Add(Text(item, ordered));
            if (ordered < missing)
                impossible.Add(Text(item, missing - ordered));
        }
        var parts = new List<string>();
        if (queued.Count > 0)
            parts.Add("Queued " + string.Join(", ", queued) + ".");
        if (impossible.Count > 0)
            parts.Add("Can't be made here: " + string.Join(", ", impossible) + " (no running machine for it, or its queue is full).");
        return string.Join(" ", parts);
    }

    public static string Text(ItemDefinition item, FixedPoint amount) => $"{(double)amount:0.##} {item.DisplayName.EvaluateText()}";

    /// <summary>Inventories whose contents can reach the welder, honouring conveyor filters for the item.</summary>
    private List<InventoryComponent> Reachable(ItemDefinition? item)
    {
        var result = new HashSet<InventoryComponent>(ReferenceEqualityComparer.Instance);
        foreach (var inventory in ConveyorSystemComponent.IterateReachableInventories(_welder, item, followEdgeDirection: false))
            result.Add(inventory);
        return result.Where(i => i != _welder && _permissions.IsFriendly(_owner, i.Entity)).ToList();
    }

    /// <summary>Containers that items from the welder can get to, the biggest first. Machines and tools aren't storage.</summary>
    private List<InventoryComponent> StorageFor(ItemDefinition item)
    {
        if (_storage.TryGetValue(item, out var known))
            return known;
        var result = new HashSet<InventoryComponent>(ReferenceEqualityComparer.Instance);
        foreach (var inventory in ConveyorSystemComponent.IterateReachableInventories(_welder, item, followEdgeDirection: true))
            result.Add(inventory);
        return _storage[item] = result.Where(i => i != _welder && MachineOf(i) == null && !i.Entity.Components.OfType<IntegrityToolComponent>().Any()
            && _permissions.IsFriendly(_owner, i.Entity)).OrderByDescending(i => i.Mass.Max).ToList();
    }

    /// <summary>Moves all of one item out of an inventory into storage. Returns how much fitted.</summary>
    public FixedPoint Store(InventoryComponent from, ItemDefinition item)
    {
        FixedPoint before = from.CountItem(item);
        foreach (var target in StorageFor(item))
        {
            FixedPoint left = from.CountItem(item);
            if (left <= 0)
                break;
            from.TransferByDef(target, item, null, left, true);
        }
        return before - from.CountItem(item);
    }

    /// <summary>Puts new items into storage, or into the welder when nothing else has room. Returns how much fitted.</summary>
    public FixedPoint Store(ItemStack stack)
    {
        FixedPoint stored = 0;
        foreach (var target in StorageFor(stack.Definition).Append(_welder))
        {
            if (stored >= stack.Amount)
                break;
            stored += target.AddItem(new ItemStack(stack.Definition, stack.Amount - stored, stack.MetaData), allowPartial: true);
        }
        return stored;
    }

    /// <summary>Items waiting to be used by a machine are not stock.</summary>
    private double InStock(ItemDefinition item)
    {
        if (!_stock.TryGetValue(item, out double amount))
            _stock[item] = amount = (double)_welder.CountItem(item)
                + Reachable(item).Where(i => MachineOf(i)?.InputInventory != i).Sum(i => (double)i.CountItem(item));
        return amount;
    }

    private static ItemConverterComponent? MachineOf(InventoryComponent inventory) =>
        inventory.Entity.Components.OfType<ItemConverterComponent>().FirstOrDefault();

    private static bool IsRunning(ItemConverterComponent machine) => !machine.Data.Has<DisabledTag>();

    private static IEnumerable<ItemConverterComponent.ConversionQueueItem> QueueOf(ItemConverterComponent machine)
    {
        var entries = new List<ItemConverterComponent.ConversionQueueItem>();
        if (machine.Data.TryGet<ItemConverterComponent.ConversionQueueItem>(out var current))
            entries.Add(current);
        foreach (var entry in machine.Data.Get<ItemConverterComponent.ConversionQueueData>().ConversionQueue)
            entries.Add(entry);
        return entries;
    }

    /// <summary>Crafts of this item ordered by a player. Entries with a Requester are another machine's ingredients.</summary>
    private FixedPoint Ordered(ItemDefinition item)
    {
        FixedPoint total = 0;
        foreach (var entry in Machines.SelectMany(QueueOf))
            if (!entry.Requester.HasValue)
                total += OutputOf(entry.Recipe.Value, item) * entry.Times;
        return total;
    }

    /// <summary>How much of an item the queues will still take from storage.</summary>
    private double StillConsumed(ItemDefinition item)
    {
        double total = 0;
        foreach (var machine in Machines)
        {
            double wanted = 0;
            foreach (var entry in QueueOf(machine))
            {
                foreach (var input in entry.Recipe.Value.Inputs)
                    if (input.Item == item)
                        wanted += (double)input.Amount * entry.Times;
                if (entry.Requester.HasValue)
                    total -= (double)OutputOf(entry.Recipe.Value, item) * entry.Times;
            }
            total += Math.Max(0, wanted - (double)machine.InputInventory.CountItem(item));
        }
        return Math.Max(0, total);
    }

    private static ItemRecipeDefinition? RecipeFor(ItemConverterComponent machine, ItemDefinition item)
    {
        foreach (var category in machine.Definition.RecipeDefinitions.Values)
            foreach (var group in category)
                foreach (var recipe in group.Recipes)
                    if (OutputOf(recipe, item) > 0)
                        return recipe;
        return null;
    }

    private static FixedPoint OutputOf(ItemRecipeDefinition recipe, ItemDefinition item)
    {
        foreach (var output in recipe.Outputs)
            if (output.Item == item)
                return output.Amount;
        return 0;
    }
}
