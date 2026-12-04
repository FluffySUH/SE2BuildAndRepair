using Keen.Game2.Simulation.GameSystems.BlockPlacement.Projections;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.Permissions;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;

namespace SE2BuildAndRepair.Game;

// Looking for blocks to weld, grind and place.
internal static partial class Repairer
{
    private const int ProjectedCandidates = 64;
    private const int GrindCandidates = 500;
    private const int DentRoundEvery = 30 * TicksPerSecond;

    /// <summary>What a welder may do to a grid.</summary>
    private enum Treatment
    {
        Nothing,        // other players' grids, always
        Care,           // weld, and grind what is painted in the grind colour
        PaintedOnly,    // nobody's grid: only grind what is painted in the grind colour
        Grind,          // the player chose to have grids like this ground down
    }

    /// <summary>Decides once per search what may happen to which grid.</summary>
    private sealed class Judge
    {
        private readonly WelderSettings _settings;
        private readonly IdentityId _owner;
        private readonly PermissionsSessionComponent _permissions;
        private readonly OwnershipSessionComponent? _ownership;
        private readonly INPCIdentityProvider? _npcs;
        private readonly HashSet<Entity> _ship;

        public Judge(Session server, IntegrityToolComponent tool, WelderSettings settings, PermissionsSessionComponent permissions)
        {
            _settings = settings;
            _permissions = permissions;
            _owner = Welder.OwnerOf(tool);
            _ownership = server.SessionComponents.TryGet<OwnershipSessionComponent>();
            _npcs = server.SessionComponents.Components.OfType<INPCIdentityProvider>().FirstOrDefault();
            _ship = [];
            if (tool.Entity.TryGet<CubeBlockComponent>()?.Grid is { } grid)
            {
                _ship.UnionWith(grid.GetAllGridsInShip());
                _ship.Add(grid.Entity);
            }
        }

        public Treatment Of(Entity grid)
        {
            bool own = _ship.Contains(grid);
            if (_settings.Search == SearchMode.OwnShip && !own)
                return Treatment.Nothing;
            // A welder without an owner is friendly with every grid without one.
            if (_permissions.IsFriendly(_owner, grid) && (own || _owner.IsValid() || !_settings.GrindUnowned))
                return Treatment.Care;
            // Never the ship the welder is part of, or it would grind away its own support.
            if (own || _ownership == null || _npcs == null)
                return Treatment.Nothing;
            var owner = OwnerOf(grid);
            if (!owner.IsValid())
                return _settings.GrindUnowned ? Treatment.Grind : Treatment.PaintedOnly;
            if (!_npcs.IsNPC(owner))
                return Treatment.Nothing;
            return (_npcs.IsHostileNPC(owner) ? _settings.GrindHostile : _settings.GrindNeutral) ? Treatment.Grind : Treatment.Nothing;
        }

        private IdentityId OwnerOf(Entity grid) => _ownership?.TryGetOwnerOf(grid) ?? default;
    }

    private static void Search(Session server, Unit unit, WelderSettings settings)
    {
        var tool = unit.Tool;
        var permissions = server.SessionComponents.TryGet<PermissionsSessionComponent>();
        if (permissions == null)
            return;
        unit.ToWeldNext.Clear();
        unit.ToGrindNext.Clear();
        unit.Damaged = unit.Projected = unit.ToGrind = unit.PlacedSinceScan = 0;
        unit.Unfinished.Clear();
        unit.ProjectedParts.Clear();
        unit.Wanted.Clear();
        foreach (var (key, setback) in unit.Setbacks.ToList())
            if (_now >= setback.Until)
                unit.Setbacks.Remove(key);

        var judge = new Judge(server, tool, settings, permissions);
        var centre = tool.Entity.Data.GetWorldTransform().Position;
        var area = WorkArea.Of(tool, settings);
        var bounds = area.GetAABB();
        var active = unit.Active.Select(j => j.Key).ToHashSet();
        // A started round of smoothing dents goes on across searches, or big grids would never get to the end.
        bool dentRound = settings.MayWeld && settings.Weld == WeldMode.Full && unit.Dents.Count == 0 && _now >= unit.NextDentRound;
        if (dentRound)
            unit.NextDentRound = _now + DentRoundEvery;

        var toWeld = new List<(Job Job, int Rank, double Distance)>();
        var toGrind = new List<(Job Job, bool Painted, int GridSize, double Distance)>();
        foreach (var entity in server.GetEntitiesOfType<CubeGridComponent>())
        {
            var grid = entity.TryGet<CubeGridComponent>();
            if (grid == null || !BoundingBoxData.GetWorldAABB(entity).Intersects(bounds))
                continue;
            var treatment = judge.Of(entity);
            bool grindAll = treatment == Treatment.Grind && settings.MayGrind;
            bool grindPainted = treatment != Treatment.Nothing && settings.MayGrind && settings.GrindColour != null;
            bool weld = treatment == Treatment.Care && settings.MayWeld && settings.Weld != WeldMode.Skeleton;
            if (!grindAll && !grindPainted && !weld)
                continue;
            var local = area.SeenFrom(entity.Data.GetWorldTransform());
            int size = grid.CubeBlockStorage.GetAllCubeBlocks().Length;
            foreach (var block in BlocksIn(grid, local.Cells()))
            {
                bool painted = settings.GrindColour != null && IsPainted(block, settings.GrindColour);
                bool grind = painted && grindPainted || grindAll && (!settings.DisableOnly || block is FunctionalBlockComponent { Functional: true });
                // Cheap, and true for nearly every block there is.
                bool done = block.EffectiveBuildProgress >= TargetOf(block.Definition, settings.Weld);
                if (!grind && (!weld || painted || done && !dentRound))
                    continue;
                if (block.Entity == tool.Entity || block.IsDestroyed || !local.Touches(block.GetTransformedOccupiedCellGroups()))
                    continue;
                if (grind)
                {
                    unit.ToGrind++;
                    if (!unit.Setbacks.ContainsKey(block) && !active.Contains(block))
                        toGrind.Add((new Job { Block = block, Definition = block.Definition, Grind = true }, painted, size, DistanceTo(block)));
                    continue;
                }
                if (IsPainted(block, settings.IgnoreColour))
                    continue;
                if (dentRound)
                    unit.Dents.Enqueue(block);
                if (done || settings.RankOf(BlockClasses.Of(block.Definition)) is not int rank)
                    continue;
                unit.Damaged++;
                unit.Unfinished.Add(block);
                foreach (var item in block.Definition.Items)
                    unit.Wanted.Add(item.Item);
                if (!unit.Setbacks.ContainsKey(block) && !active.Contains(block))
                    toWeld.Add((new Job { Block = block, Definition = block.Definition }, rank, DistanceTo(block)));
            }
        }
        foreach (var item in toWeld.OrderBy(w => w.Rank).ThenBy(w => w.Distance))
            unit.ToWeldNext.Enqueue(item.Job);
        // Painted blocks were picked one by one, so they come last, after whole wrecks, as in the SE1 mod.
        foreach (var item in toGrind.OrderBy(g => g.Painted).ThenBy(g => settings.Order == GrindOrder.SmallestGrid ? g.GridSize : 0)
                     .ThenBy(g => settings.Order == GrindOrder.Farthest ? -g.Distance : g.Distance).Take(GrindCandidates))
            unit.ToGrindNext.Enqueue(item.Job);

        if (settings.Projections && Settings.Current.BuildProjections && settings.MayWeld && tool.Definition.CanAffectProjections)
            SearchProjections(server, unit, settings, judge, area, bounds, active);
        foreach (var item in unit.ProjectedParts.Keys)
            unit.Wanted.Add(item);

        double DistanceTo(CubeBlockComponent block)
        {
            var position = block.Entity.Data.GetWorldTransform().Position;
            return Vector3D.Distance(in position, in centre);
        }
    }

    private static void SearchProjections(Session server, Unit unit, WelderSettings settings, Judge judge, OrientedBoundingBoxD area, BoundingBoxD bounds, HashSet<object> active)
    {
        var projections = server.SessionComponents.TryGet<GridProjectionsSessionComponent>();
        if (projections == null)
            return;
        var parts = new Dictionary<CubeBlockDefinition, List<ItemAmount>>();
        var found = new List<(GridProjectionAABBComponent Projection, CubeGridComponent? Grid, CubeBlockDefinition Definition, RelativeTransform Transform, int Rank)>();
        foreach (var projection in projections.Projections)
        {
            var bundle = projection.Source.ProjectionData;
            if (bundle == null || bundle.RootBuilders.Length == 0 || !projection.AggregatedWorldBoundingBox.Intersects(bounds))
                continue;
            var grid = projections.TryGetParentGrid(projection.Source);
            if (judge.Of(grid?.Entity ?? projection.Entity) != Treatment.Care)
                continue;
            var local = area.SeenFrom(bundle.GetWorldTransform(0, projection.Entity.Data.GetWorldTransform()));
            foreach (var child in bundle.RootBuilders[0].TryGetDirectChilds())
            {
                var definition = child.Definition.TryGetDefinition<CubeBlockComponent, CubeBlockDefinition>();
                if (definition == null || settings.RankOf(BlockClasses.Of(definition)) is not int rank)
                    continue;
                var transform = child.GetChildTransform();
                if (!local.Touches(definition.GetTransformedOccupiedCellGroups(transform)))
                    continue;
                // A projected block in the grind colour would be ground down as soon as it stands.
                if (child.TryGetOB<CubeBlockComponent, CubeBlockObjectBuilder>()?.Color is { } colour && Paint.Of(colour.H, colour.S, colour.V) is var paint
                    && (settings.IgnoreColour?.Matches(paint) == true || settings.GrindColour?.Matches(paint) == true))
                    continue;
                unit.Projected++;
                if (!parts.TryGetValue(definition, out var items))
                    parts[definition] = items = PartsToBuild(definition, settings.Weld);
                foreach (var item in items)
                    Add(unit.ProjectedParts, item.Item, item.Amount);
                found.Add((projection, grid, definition, transform, rank));
            }
        }

        int candidates = 0;
        var started = new HashSet<GridProjectionAABBComponent>(ReferenceEqualityComparer.Instance);
        foreach (var (projection, grid, definition, transform, _) in found.OrderBy(f => f.Rank))
        {
            if (candidates >= ProjectedCandidates)
                break;
            // A projection that isn't attached to anything yet gets one first block; the rest follows from it.
            var cells = definition.GetTransformedOccupiedCellGroups(transform);
            if (grid == null ? started.Contains(projection) : !HasNeighbour(grid, cells))
                continue;
            var job = new Job { Projection = projection, Definition = definition, Cell = FirstCell(cells) };
            if (unit.Setbacks.ContainsKey(job.Key) || active.Contains(job.Key))
                continue;
            unit.ToWeldNext.Enqueue(job);
            started.Add(projection);
            candidates++;
        }
    }

    /// <summary>Parts for a projected block, up to where this mode stops welding.</summary>
    private static List<ItemAmount> PartsToBuild(CubeBlockDefinition definition, WeldMode mode)
    {
        var buffer = new Buffer<ItemAmount>(32, Allocator.Pool);
        try
        {
            float target = mode == WeldMode.Full ? 1 : Math.Max(TargetOf(definition, mode), definition.GetInitialBuildProgress());
            definition.GetItemsForProgress(buffer, 0, target);
            var parts = new List<ItemAmount>(buffer.Count);
            for (int i = 0; i < buffer.Count; i++)
                parts.Add(buffer[i]);
            return parts;
        }
        finally
        {
            buffer.Dispose();
        }
    }

    private static HashSet<CubeBlockComponent> BlocksIn(CubeGridComponent grid, BoundingBoxI cells)
    {
        var result = new HashSet<CubeBlockComponent>(ReferenceEqualityComparer.Instance);
        var buffer = new Buffer<CubeBlockComponent>(64, Allocator.Pool);
        try
        {
            grid.CubeBlockStorage.GetCubeBlocks(cells, buffer);
            for (int i = 0; i < buffer.Count; i++)
                result.Add(buffer[i]);
        }
        finally
        {
            buffer.Dispose();
        }
        return result;
    }

    private static bool HasNeighbour(CubeGridComponent grid, CubeBlockDefinition.OccupiedGridCellsEnumerator groups)
    {
        foreach (var cells in groups)
        {
            var around = cells;
            if (!grid.CubeBlockStorage.IsAreaEmpty(around.Inflate(1)))
                return true;
        }
        return false;
    }

    private static Vector3I FirstCell(CubeBlockDefinition.OccupiedGridCellsEnumerator groups)
    {
        foreach (var cells in groups)
            return cells.Min;
        return default;
    }
}
