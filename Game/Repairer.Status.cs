using System.Diagnostics;
using Keen.Game2.Simulation.GameSystems.BlockPlacement;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.Permissions;
using Keen.Game2.Simulation.GameSystems.Player;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Multiplayer.SecureIds;
using SE2Core;

namespace SE2BuildAndRepair.Game;

// What the status box and the control panel show, and the missing parts.
internal static partial class Repairer
{
    private static StatusView? StatusOfAimedWelder(Session server, IdentityId player)
    {
        if (ToolOf(AimedEntity(server, player)) is not { } tool || SettingsOf(tool) is not (true, var settings))
            return null;
        var (status, unit) = StatusOf(tool, settings);
        if (unit == null)
            return status;
        var missing = MissingParts(server, unit);
        return missing.Count == 0 ? status : status with
        {
            Lines = [.. status.Lines, "Missing parts: " + string.Join(", ", missing.Take(8).Select(m => Supply.Text(m.Item, m.Missing))) + (missing.Count > 8 ? ", ..." : "")],
        };
    }

    /// <summary>The control panel's section for the selected block, or null when it isn't a welder.</summary>
    private static PanelView? ViewOf(Session server, EntityId block)
    {
        if (ToolOf(Resolve(server, block)) is not { } tool)
            return null;
        var (on, settings) = SettingsOf(tool);
        string name = WelderSettings.NameWithoutTag((tool.Entity.TryGet<CubeBlockComponent>() as FunctionalBlockComponent)?.DisplayName.EvaluateText() ?? "");
        var numbers = new PanelNumbers(name == "" ? "Welder" : name, WelderState.Off);
        if (!on)
            return new PanelView(numbers, false, settings, new StatusView("Build and repair", ["Off. This is a normal welder."]), [], false, null);
        var (status, unit) = StatusOf(tool, settings);
        if (unit == null)
            return new PanelView(numbers with { State = WelderState.Stopped }, true, settings, status, [], false, null);
        var missing = MissingParts(server, unit);
        var state = unit.Active.Count > 0 ? WelderState.Working : unit.Damaged + unit.Projected + unit.ToGrind > 0 ? WelderState.Waiting : WelderState.Idle;
        return new PanelView(new PanelNumbers(numbers.Name, state, unit.Damaged, unit.Projected, unit.ToGrind), true, settings, status,
            missing.Select(m => (Supply.Text(m.Item, m.Missing), m.Ordered >= m.Missing ? "being made" : m.Ordered > 0 ? $"{(double)m.Ordered:0.##} being made" : "")).ToList(),
            missing.Any(m => m.Ordered < m.Missing), _now < unit.MessageUntil ? unit.Message : null);
    }

    private static string? Order(Session server, Unit? unit, IdentityId player)
    {
        if (unit == null)
            return null;
        string message = Supply.Of(server, player, InventoryOf(unit.Tool))?.Order(NeededParts(server, unit)) ?? "This welder has no inventory.";
        Log.Write($"Send to be built: {message}");
        unit.NextMissing = 0;
        return message;
    }

    private static bool MayUse(Session server, IdentityId player, IntegrityToolComponent tool) =>
        server.SessionComponents.TryGet<PermissionsSessionComponent>()?.IsFriendly(player, tool.Entity) == true;

    private static Paint? PaintOf(Session server, IdentityId player)
    {
        if (server.SessionComponents.Components.OfType<IPerPlayerData>().FirstOrDefault()?.GetPerPlayerData<PaintToolPerPlayerData>(player) is not { } data)
            return null;
        var colour = data.Color;
        return Paint.Of(colour.H, colour.S, colour.V);
    }

    private static Entity? Resolve(Session server, EntityId block) =>
        server.SessionComponents.Components.OfType<ISecureEntityIds>().FirstOrDefault()?.TryGetEntity(block, null);

    private static IntegrityToolComponent? ToolOf(Entity? block) =>
        block?.Components.OfType<IntegrityToolComponent>().FirstOrDefault() is { } tool
        && tool is not IntegrityHandToolComponent && tool.Definition.IntegrityChange > 0 ? tool : null;

    private static InventoryComponent? InventoryOf(IntegrityToolComponent tool) =>
        tool.Entity.Components.OfType<InventoryComponent>().FirstOrDefault();

    private static (StatusView Status, Unit? Unit) StatusOf(IntegrityToolComponent tool, WelderSettings settings)
    {
        const string title = "Build and repair";
        if (tool.Entity.Data.Has<DisabledTag>())
            return (new StatusView(title, ["Not running: no power, damaged or turned off."]), null);
        if (!tool.IsActive)
            return (new StatusView(title, ["Switched off. Set \"Mode selection\" to On in its terminal."]), null);
        if (!Units.TryGetValue(tool, out var unit))
            return (new StatusView(title, ["Starting..."]), null);

        var lines = new List<string>();
        AddWork(lines, "Working on: ", unit.Active.Where(j => !j.Grind));
        AddWork(lines, "Grinding: ", unit.Active.Where(j => j.Grind));
        if (unit.Damaged > 0)
            lines.Add(StatusView.ToRepair + unit.Damaged);
        if (unit.Projected > 0)
            lines.Add(StatusView.ToBuild + unit.Projected);
        if (unit.ToGrind > 0)
            lines.Add(StatusView.ToGrind + unit.ToGrind);
        if (unit.Full && unit.ToGrind > 0)
            lines.Add("Grinding is paused: this welder is full" + (settings.Push ? " and there is no room in connected storage." : "."));
        var waiting = unit.Setbacks.Values.Select(b => b.Waiting).OfType<CubeBlockDefinition>().Select(NameOf).Distinct().ToList();
        if (waiting.Count > 0)
            lines.Add("No progress, trying again later: " + string.Join(", ", waiting.Take(5)) + (waiting.Count > 5 ? ", ..." : ""));
        if (unit.Active.Count == 0)
            lines.AddRange(unit.Setbacks.Values.Select(s => s.Reason).OfType<string>().Distinct());
        if (lines.Count == 0)
            lines.Add("Nothing to do.");
        return (new StatusView(title, lines), unit);
    }

    private static void AddWork(List<string> lines, string label, IEnumerable<Job> jobs)
    {
        string text = string.Join(", ", jobs.GroupBy(j => NameOf(j.Definition)).Select(g => g.Count() > 1 ? $"{g.Count()} x {g.Key}" : g.Key));
        if (text.Length > 0)
            lines.Add(label + text);
    }

    private static Entity? AimedEntity(Session server, IdentityId player)
    {
        foreach (var entity in server.GetEntitiesOfType<InteractedEntityProviderServerComponent>())
            if (entity.TryGet<InteractedEntityProviderServerComponent>()?.InteractedEntity is { } aimed
                && entity.Components.OfType<OwnershipComponent>().FirstOrDefault()?.Owner == player)
                return aimed;
        return null;
    }

    /// <summary>Parts for all the work in range that are neither in the welder nor in connected storage.</summary>
    private static IReadOnlyList<Shortage> MissingParts(Session server, Unit unit)
    {
        if (_now < unit.NextMissing)
            return unit.Missing;
        long start = Stopwatch.GetTimestamp();
        try
        {
            unit.Missing = Supply.Of(server, Welder.OwnerOf(unit.Tool), InventoryOf(unit.Tool))?.ShortagesOf(NeededParts(server, unit)) ?? [];
        }
        catch (Exception ex)
        {
            Log.Write($"Counting missing parts failed: {ex}");
            unit.Missing = [];
            unit.NextMissing = _now + 10 * TicksPerSecond;
            return unit.Missing;
        }
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (ms > 5)
            Log.Write($"Counting missing parts for {unit.Unfinished.Count} unfinished blocks took {ms:0.0} ms");
        unit.NextMissing = _now + After(ms, 1);
        return unit.Missing;
    }

    private static Dictionary<ItemDefinition, FixedPoint> NeededParts(Session server, Unit unit)
    {
        if (unit.Settings is not { } settings || Welder.IsCreative(unit.Tool))
            return new();
        var total = new Dictionary<ItemDefinition, FixedPoint>(unit.ProjectedParts);
        var needed = new Dictionary<ItemDefinition, FixedPoint>();
        foreach (var block in unit.Unfinished)
        {
            if (!server.Entities.Contains(block.Entity) || block.IsDestroyed)
                continue;
            float rest = settings.Weld == WeldMode.Full ? 1f : TargetOf(block.Definition, settings.Weld) - block.EffectiveBuildProgress;
            if (rest <= 0)
                continue;
            needed.Clear();
            var buffer = new Buffer<ItemAmount>(32, Allocator.Pool);
            try
            {
                block.GetItemsDelta(buffer, ref rest);
                for (int i = 0; i < buffer.Count; i++)
                    Add(needed, buffer[i].Item, buffer[i].Amount);
            }
            finally
            {
                buffer.Dispose();
            }
            foreach (var (item, amount) in needed)
                Add(total, item, FixedPoint.Max(amount - block.CountPrepaidItem(item), 0));
        }
        return total;
    }

    private static void Add(Dictionary<ItemDefinition, FixedPoint> parts, ItemDefinition item, FixedPoint amount) =>
        parts[item] = parts.GetValueOrDefault(item) + amount;

    private static string Explain(BuildResultEnum reason) =>
        reason.HasFlag(BuildResultEnum.FailedPCU) ? "block limit (PCU) reached"
        : reason.HasFlag(BuildResultEnum.FailedOwnership) ? "not your grid"
        : (reason & (BuildResultEnum.FailedOccupiedGridCells | BuildResultEnum.FailedOccupiedCollision | BuildResultEnum.FailedOccupiedVoxel)) != 0 ? "something is in the way"
        : reason.HasFlag(BuildResultEnum.FailedMissingMountPoint) ? "nothing to attach to yet"
        : "not allowed here";

    private static string NameOf(CubeBlockDefinition block) => block.LocalizableBlockTypeDisplayName.EvaluateText();
}
