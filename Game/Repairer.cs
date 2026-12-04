using System.Collections.Concurrent;
using System.Diagnostics;
using Keen.Game2.Simulation.GameSystems.BlockPlacement;
using Keen.Game2.Simulation.GameSystems.BlockPlacement.Projections;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.BoneStorage;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Multiplayer.SecureIds;
using SE2Core;

namespace SE2BuildAndRepair.Game;

/// <summary>
/// Finds work around every build and repair welder and does it, a few blocks at a time. Everything here runs
/// on the server: <see cref="TryWork"/> inside the welder's own step, <see cref="AfterTick"/> between steps.
/// </summary>
internal static partial class Repairer
{
    private const int TicksPerSecond = 60;
    private const int GiveUpAfter = 3 * TicksPerSecond;     // no progress: let another block have the slot
    private const int RetryLater = 15 * TicksPerSecond;
    private const int RetryPlacement = 5 * TicksPerSecond;
    private const int PlacementsPerStep = 8;
    private const int StartsPerStep = 16;
    private const int DentsPerStep = 50;
    private const float GrinderSpeed = 1.35f;               // the game's grinder compared with its welder
    private const float FullAt = 0.95f;
    private const float Whole = 0.9999f;

    /// <summary>One block to repair, finish or grind, or one projected block to place.</summary>
    private sealed class Job
    {
        public required CubeBlockDefinition Definition;
        public CubeBlockComponent? Block;
        public GridProjectionAABBComponent? Projection;
        public Vector3I Cell;
        public bool Grind;
        public long LastProgress;

        public object Key => Block != null ? Block : (Projection!, Cell);
    }

    /// <summary>A job that got nowhere, and why. It is tried again later. No reason means parts are missing.</summary>
    private sealed record Setback(long Until, string? Reason, CubeBlockDefinition? Waiting = null);

    private sealed class Unit
    {
        public required IntegrityToolComponent Tool;
        public WelderSettings? Settings;                                          // null: a normal welder
        public long LastSeen, NextNameCheck, NextWork, NextScan, NextDentRound, NextItems;
        public bool Working, Full;
        public int Damaged, Projected, ToGrind, PlacedSinceScan;
        public readonly List<Job> Active = new();
        public readonly Queue<Job> ToWeldNext = new(), ToGrindNext = new();
        public readonly Dictionary<object, Setback> Setbacks = new();
        public readonly Queue<CubeBlockComponent> Dents = new();
        public readonly List<CubeBlockComponent> Unfinished = new();              // as of the last search
        public readonly Dictionary<ItemDefinition, FixedPoint> ProjectedParts = new(); // as of the last search
        public readonly HashSet<ItemDefinition> Wanted = new();                   // kept in the welder for its work
        public IReadOnlyList<Shortage> Missing = [];
        public long NextMissing, MessageUntil;
        public string? Message;
        public string LastLog = "", LastStuck = "";

        public bool Idle => Active.Count == 0 && ToWeldNext.Count == 0 && ToGrindNext.Count == 0;

        public void Forget()
        {
            Active.Clear();
            ToWeldNext.Clear();
            ToGrindNext.Clear();
            Dents.Clear();
        }
    }

    private static readonly ConcurrentDictionary<IntegrityToolComponent, Unit> Units = new(ReferenceEqualityComparer.Instance);
    private static readonly object Gate = new();
    private static long _now;
    private static List<(IntegrityToolComponent Tool, WelderSettings Settings)> _shownAreas = new();

    public static void Reset()
    {
        lock (Gate)
        {
            Units.Clear();
            _shownAreas = new();
            AreaDrawer.Areas = [];
            ControlPanelSection.Clicks.Clear();
        }
        StatusHud.Show(null);
    }

    // ---- working --------------------------------------------------------------------------

    /// <summary>True when this welder is a build and repair system, so the game must not run its normal step.</summary>
    public static bool TryWork(IntegrityToolComponent tool)
    {
        if (tool is IntegrityHandToolComponent || tool.Definition.IntegrityChange <= 0)
            return false;
        lock (Gate)
        {
            var unit = Units.GetOrAdd(tool, static t => new Unit { Tool = t });
            unit.LastSeen = _now;
            if (_now >= unit.NextNameCheck)
            {
                unit.NextNameCheck = _now + TicksPerSecond;
                var (on, settings) = SettingsOf(tool);
                if (!on)
                    unit.Settings = null;
                else if (!settings.Equals(unit.Settings))
                {
                    // Other settings can make any job it was doing wrong.
                    unit.Settings = settings;
                    unit.Forget();
                    unit.Setbacks.Clear();
                    unit.NextScan = unit.NextMissing = 0;
                }
            }
            if (unit.Settings is not { } current)
                return false;
            if (_now < unit.NextWork)
                return true;
            unit.NextWork = _now + Math.Max(1, tool.Definition.IntegrityChangeFrequency);
            try
            {
                Work(unit, current);
            }
            catch (Exception ex)
            {
                // Drop what it was doing and look again later, so one odd block can't stop everything.
                Log.Write($"Work step failed: {ex}");
                unit.Forget();
                unit.NextScan = unit.NextWork = _now + 10 * TicksPerSecond;
                unit.Working = false;
            }
            tool.IsWorking = unit.Working;
            return true;
        }
    }

    private static void Work(Unit unit, WelderSettings own)
    {
        var tool = unit.Tool;
        var settings = Settings.Current;
        var session = tool.Entity.GetSession();
        float seconds = tool.Definition.IntegrityChange * Math.Max(1, tool.Definition.IntegrityChangeFrequency) / TicksPerSecond * settings.Speed * Welder.WorldSpeed(tool);
        bool progress = false;
        int placements = 0;
        unit.Full = InventoryOf(tool) is { } inventory && Supply.Fill(inventory) >= FullAt;
        if (unit.Full)
            unit.Active.RemoveAll(j => j.Grind); // there is nowhere to put what comes off
        try
        {
            for (int i = unit.Active.Count - 1; i >= 0; i--)
                if (Step(unit, session, unit.Active[i], seconds, ref placements, ref progress))
                    unit.Active.RemoveAt(i);
            // Blocks placed since the last search aren't in the list yet but will need a slot.
            int started = 0; // most jobs are over at once with a fast welder, so the slots alone are no limit
            while (started++ < StartsPerStep && unit.Active.Count + unit.PlacedSinceScan < settings.BlocksAtOnce && placements < PlacementsPerStep && Next(unit, own) is { } job)
            {
                job.LastProgress = _now;
                if (!Step(unit, session, job, seconds, ref placements, ref progress))
                    unit.Active.Add(job);
            }
            if (unit.Idle)
                for (int i = 0; i < DentsPerStep && unit.Dents.TryDequeue(out var block); i++)
                    if (session.Entities.Contains(block.Entity) && !block.IsDestroyed)
                        progress |= DeformationsHelper.ResetDeformationForBlock(block);
        }
        finally
        {
            Welder.SendRequests(tool);
            Welder.SpillOverflow(tool);
        }
        unit.Working = progress;
        if (progress)
            Welder.Sparks(tool, unit.Active.Count > 0 && unit.Active.All(j => j.Grind) ? -seconds : seconds);
    }

    /// <summary>The next job of the preferred kind, or of the other kind when there is none.</summary>
    private static Job? Next(Unit unit, WelderSettings own)
    {
        bool grindFirst = own.Work is WorkMode.GrindFirst or WorkMode.GrindOnly;
        if (Dequeue(unit, grindFirst) is { } preferred)
            return preferred;
        return unit.Active.Any(j => j.Grind == grindFirst) ? null : Dequeue(unit, !grindFirst);
    }

    private static Job? Dequeue(Unit unit, bool grind)
    {
        if (grind && unit.Full)
            return null;
        while ((grind ? unit.ToGrindNext : unit.ToWeldNext).TryDequeue(out var job))
            if (!TakenByAnother(unit, job.Key))
                return job;
        return null;
    }

    /// <summary>Welders whose areas overlap share the work instead of doing the same block.</summary>
    private static bool TakenByAnother(Unit unit, object key)
    {
        foreach (var other in Units.Values)
            if (other != unit)
                foreach (var job in other.Active)
                    if (job.Key.Equals(key))
                        return true;
        return false;
    }

    /// <summary>One step of work on one block. True when it is finished with, for now or for good.</summary>
    private static bool Step(Unit unit, Session session, Job job, float seconds, ref int placements, ref bool progress)
    {
        if (job.Block is { } block)
        {
            if (!session.Entities.Contains(block.Entity) || block.IsDestroyed)
                return true;
            return job.Grind ? GrindStep(unit, session, job, block, seconds, ref progress) : WeldStep(unit, session, job, block, seconds, ref progress);
        }

        var projection = job.Projection!;
        if (!session.Entities.Contains(projection.Entity) || projection.Source.ProjectionData == null || projection.TryGetBlockAt(0, job.Cell) is not { } child)
            return true;
        placements++;
        var (placed, refused) = Welder.Place(unit.Tool, projection.Source, child);
        if (placed)
        {
            progress = true;
            unit.PlacedSinceScan++;
            unit.NextScan = Math.Min(unit.NextScan, _now + TicksPerSecond / 2);
            return true;
        }
        if (refused is { } reason)
        {
            unit.Setbacks[job.Key] = new Setback(_now + RetryPlacement, "Can't place some blocks: " + Explain(reason));
            return true;
        }
        return GivesUp(unit, job, null);
    }

    private static bool WeldStep(Unit unit, Session session, Job job, CubeBlockComponent block, float seconds, ref bool progress)
    {
        float target = TargetOf(job.Definition, unit.Settings!.Weld);
        float before = block.EffectiveBuildProgress;
        if (before >= target)
            return true;
        Welder.Weld(unit.Tool, block, Math.Clamp(seconds / Math.Max(0.01f, job.Definition.BuildTime), 0, 1));
        if (!session.Entities.Contains(block.Entity))
            return true;
        if (block.EffectiveBuildProgress > before)
        {
            progress = true;
            job.LastProgress = _now;
            DeformationsHelper.ResetDeformationForBlock(block);
        }
        return block.EffectiveBuildProgress >= target || GivesUp(unit, job, null);
    }

    private static bool GrindStep(Unit unit, Session session, Job job, CubeBlockComponent block, float seconds, ref bool progress)
    {
        if (unit.Settings!.DisableOnly && !IsPainted(block, unit.Settings.GrindColour) && block is not FunctionalBlockComponent { Functional: true })
            return true;
        float amount = -Math.Clamp(seconds * GrinderSpeed / Math.Max(0.01f, job.Definition.BuildTime), 0, 1);
        if (!Welder.MayChange(unit.Tool, block, amount))
        {
            unit.Setbacks[job.Key] = new Setback(_now + 4 * RetryLater, "Can't grind some blocks: not allowed here");
            return true;
        }
        float before = block.EffectiveBuildProgress;
        bool changed = Welder.Grind(unit.Tool, block, amount);
        if (!session.Entities.Contains(block.Entity) || block.IsDestroyed || block.EffectiveBuildProgress <= 0)
        {
            progress = true;
            return true;
        }
        if (changed && block.EffectiveBuildProgress < before)
        {
            progress = true;
            job.LastProgress = _now;
        }
        return GivesUp(unit, job, "Can't grind some blocks: something is in the way");
    }

    private static bool GivesUp(Unit unit, Job job, string? reason)
    {
        if (_now - job.LastProgress < GiveUpAfter)
            return false;
        unit.Setbacks[job.Key] = new Setback(_now + RetryLater, reason, reason == null ? job.Definition : null);
        string log = $"No progress on {NameOf(job.Definition)}" + (job.Block is { } block ? $" at {block.EffectiveBuildProgress:0.#####} (built {block.BuildProgress:0.#####}, health {block.HealthIntegrity:0.#####})" : " (projected)");
        if (log != unit.LastStuck)
            Log.Write(unit.LastStuck = log);
        return true;
    }

    /// <summary>How far existing blocks are welded. Nothing is welded on in skeleton mode.</summary>
    private static float TargetOf(CubeBlockDefinition definition, WeldMode mode) => mode switch
    {
        WeldMode.Functional => Math.Clamp(definition.MinFunctionalBuildProgress + 0.001f, 0.01f, Whole),
        WeldMode.Skeleton => 0,
        _ => Whole,
    };

    private static bool IsPainted(CubeBlockComponent block, Paint? paint) =>
        paint is { } wanted && block.Color is { } colour && Paint.Of(colour.H, colour.S, colour.V).Matches(wanted);

    // ---- between steps --------------------------------------------------------------------

    public static void AfterTick(Session server, IdentityId? player)
    {
        lock (Gate)
        {
            _now++;
            foreach (var (tool, unit) in Units)
                if (_now - unit.LastSeen > 2 * TicksPerSecond || !server.Entities.Contains(tool.Entity))
                    Units.TryRemove(tool, out _); // switched off, without power or gone
            // One search and one round of moving items per tick is plenty.
            foreach (var unit in Units.Values)
                if (unit.Settings is { } settings && _now >= unit.NextScan)
                {
                    SearchFor(server, unit, settings);
                    break;
                }
            foreach (var unit in Units.Values)
                if (unit.Settings is { } settings && _now >= unit.NextItems)
                {
                    MoveItems(server, unit, settings);
                    break;
                }

            bool clicked = false;
            while (ControlPanelSection.Clicks.TryDequeue(out var click))
                if (player is IdentityId by)
                {
                    Handle(server, click, by);
                    clicked = true;
                }
            bool refresh = _now % (TicksPerSecond / 2) == 0;
            if (refresh)
                StatusHud.Show(player is IdentityId id ? StatusOfAimedWelder(server, id) : null);
            if ((refresh || clicked) && ControlPanelSection.Selected is { } selected)
                ControlPanelSection.Publish(selected, ViewOf(server, selected));
            if (refresh || clicked)
                _shownAreas = AreasToShow(server);
            AreaDrawer.Areas = _shownAreas.Count == 0 ? [] : _shownAreas.Where(a => server.Entities.Contains(a.Tool.Entity)).Select(a => WorkArea.Of(a.Tool, a.Settings)).ToArray();
        }
    }

    private static void SearchFor(Session server, Unit unit, WelderSettings settings)
    {
        long start = Stopwatch.GetTimestamp();
        try
        {
            Search(server, unit, settings);
        }
        catch (Exception ex)
        {
            Log.Write($"Search failed: {ex}");
            unit.NextScan = _now + 10 * TicksPerSecond;
            return;
        }
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        unit.NextScan = _now + After(ms, 2);
        string log = $"{unit.Damaged} to repair or finish, {unit.Projected} projected, {unit.ToGrind} to grind, {unit.Setbacks.Count} on hold";
        if (log != unit.LastLog)
            Log.Write($"{unit.LastLog = log} ({ms:0.0} ms)");
    }

    /// <summary>Ticks to wait so that something which took this long takes about 1% of the time.</summary>
    private static long After(double ms, int atLeastSeconds) => Math.Max(atLeastSeconds * TicksPerSecond, (long)(ms * 100 * TicksPerSecond / 1000));

    private static List<(IntegrityToolComponent, WelderSettings)> AreasToShow(Session server)
    {
        var shown = new List<(IntegrityToolComponent, WelderSettings)>();
        foreach (var unit in Units.Values)
            if (unit.Settings is { ShowArea: true } settings)
                shown.Add((unit.Tool, settings));
        // The selected one is shown even while it is switched off, to set it up.
        if (ControlPanelSection.Selected is { } selected && ToolOf(Resolve(server, selected)) is { } tool && !shown.Any(s => s.Item1 == tool)
            && SettingsOf(tool) is (true, { ShowArea: true } own))
            shown.Add((tool, own));
        return shown;
    }

    // ---- settings and orders from the control panel ---------------------------------------

    private static (bool On, WelderSettings Settings) SettingsOf(IntegrityToolComponent tool) =>
        tool.Entity.TryGet<CubeBlockComponent>() is FunctionalBlockComponent block
            ? WelderSettings.Read(block.DisplayName.RawText, Settings.Current.DefaultRange) : (false, WelderSettings.ForRange(Settings.Current.DefaultRange));

    private static void Handle(Session server, PanelClick click, IdentityId player)
    {
        if (ToolOf(Resolve(server, click.Block)) is not { } tool)
            return;
        Units.TryGetValue(tool, out var unit);
        string? message;
        try
        {
            message = !MayUse(server, player, tool) ? "This welder doesn't belong to you or your faction."
                : click.Change == null ? Order(server, unit, player) : Change(server, tool, click, player);
        }
        catch (Exception ex)
        {
            Log.Write($"Click in the control panel failed: {ex}");
            message = "Something went wrong. The details are in the log.";
        }
        if (unit == null)
            return;
        unit.Message = message;
        unit.MessageUntil = _now + 20 * TicksPerSecond;
    }

    private static string? Change(Session server, IntegrityToolComponent tool, PanelClick click, IdentityId player)
    {
        if (tool.Entity.TryGet<CubeBlockComponent>() is not FunctionalBlockComponent block)
            return null;
        float range = Settings.Current.DefaultRange;
        var (on, settings) = SettingsOf(tool);
        var (nowOn, changed) = click.Change!(new PanelChange(on, settings, PaintOf(server, player)));
        string name = WelderSettings.Write(block.DisplayName.RawText, nowOn, changed, range);
        if (name == block.DisplayName.RawText)
            return null;
        block.DisplayName = new Keen.VRage.Library.Localization.LocalizableText(name);
        Log.Write($"Settings changed: {name}");
        if (Units.TryGetValue(tool, out var unit))
            unit.NextNameCheck = 0;
        return null;
    }
}
