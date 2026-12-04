using System.Diagnostics;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.FloatingObjects;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using SE2Core;

namespace SE2BuildAndRepair.Game;

// Emptying the welder into storage and picking up what lies around.
internal static partial class Repairer
{
    private const int ItemsPerSweep = 50;
    private const float PushEverythingAt = 0.75f;

    private static void MoveItems(Session server, Unit unit, WelderSettings settings)
    {
        long start = Stopwatch.GetTimestamp();
        try
        {
            if ((settings.Push || settings.Collect) && Supply.Of(server, Welder.OwnerOf(unit.Tool), InventoryOf(unit.Tool)) is { } supply)
            {
                var moved = new Dictionary<ItemDefinition, FixedPoint>();
                if (settings.Push)
                    Push(unit, supply);
                if (settings.Collect && (!settings.CollectWhenIdle || unit.Idle))
                    Collect(server, unit, settings, supply, moved);
                if (moved.Count > 0)
                    Log.Write("Collected " + string.Join(", ", moved.Select(m => Supply.Text(m.Key, m.Value))));
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Moving items failed: {ex}");
            unit.NextItems = _now + 10 * TicksPerSecond;
            return;
        }
        unit.NextItems = _now + After(Stopwatch.GetElapsedTime(start).TotalMilliseconds, 2);
    }

    /// <summary>Moves what the work doesn't need to storage, and everything when the welder is getting full.</summary>
    private static void Push(Unit unit, Supply supply)
    {
        bool everything = supply.WelderFill > PushEverythingAt;
        foreach (var item in Supply.ContentsOf(supply.Welder).Distinct().ToList())
            if (everything || !unit.Wanted.Contains(item))
                supply.Store(supply.Welder, item);
    }

    private static void Collect(Session server, Unit unit, WelderSettings settings, Supply supply, Dictionary<ItemDefinition, FixedPoint> moved)
    {
        var area = WorkArea.Of(unit.Tool, settings);
        int left = ItemsPerSweep;
        foreach (var entity in server.GetEntitiesOfType<FloatingObjectComponent>().ToList())
        {
            if (left <= 0)
                return;
            if (entity.TryGet<FloatingObjectComponent>() is not { ItemType: { } item } loose || loose.Amount <= 0 || !MayCollect(item) || !IsIn(entity))
                continue;
            left--;
            var stored = supply.Store(new ItemStack(item, loose.Amount, loose.MetaData));
            if (stored <= 0)
                continue;
            Add(moved, item, stored);
            loose.Amount -= stored; // the game removes it at zero
        }
        // Dropped backpacks and the like.
        foreach (var entity in server.GetEntitiesOfType<FloatingContainerServerComponent>().ToList())
        {
            if (left <= 0)
                return;
            if (!IsIn(entity) || entity.TryGet("Inventory") is not InventoryComponent inventory)
                continue;
            bool any = false;
            foreach (var item in Supply.ContentsOf(inventory).Distinct().Where(MayCollect).ToList())
            {
                var stored = supply.Store(inventory, item);
                if (stored <= 0)
                    continue;
                any = true;
                left--;
                Add(moved, item, stored);
            }
            if (any && !Supply.ContentsOf(inventory).Any())
                entity.TryGet<FloatingContainerServerComponent>()?.OnContainerClosed(); // an empty one disappears
        }

        bool IsIn(Entity entity)
        {
            var position = entity.Data.GetWorldTransform().Position;
            return area.Contains(in position);
        }
    }

    private static bool MayCollect(ItemDefinition item) => (item.Type & ItemTypes.Quest) == 0;
}
