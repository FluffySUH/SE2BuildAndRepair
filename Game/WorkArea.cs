using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.Core;
using Keen.VRage.Library.Mathematics;

namespace SE2BuildAndRepair.Game;

/// <summary>The box a welder works in. It turns with the welder.</summary>
internal static class WorkArea
{
    public static OrientedBoundingBoxD Of(IntegrityToolComponent tool, WelderSettings settings)
    {
        var reach = new Vector3D(settings.ReachX, settings.ReachY, settings.ReachZ);
        var offset = new Vector3D(settings.OffsetX, settings.OffsetY, settings.OffsetZ);
        var box = new BoundingBoxD(offset - reach, offset + reach);
        var transform = tool.Entity.Data.GetWorldTransform();
        return new OrientedBoundingBoxD(in box, (MatrixD)transform);
    }

    /// <summary>The same box as seen from a grid, so its blocks can be tested without moving them.</summary>
    public static OrientedBoundingBoxD SeenFrom(this in OrientedBoundingBoxD area, WorldTransform grid) => area.TransformInv(grid.Orientation, in grid.Position);

    public static BoundingBoxI Cells(this in OrientedBoundingBoxD local)
    {
        var bounds = local.GetAABB();
        return CubeGridCoords.LocalToGrid(new BoundingBox((Vector3)bounds.Min, (Vector3)bounds.Max));
    }

    public static bool Touches(this in OrientedBoundingBoxD local, CubeBlockDefinition.OccupiedGridCellsEnumerator groups)
    {
        foreach (var cells in groups)
            if (local.Intersects(CubeGridCoords.GridToLocal(cells)))
                return true;
        return false;
    }
}
