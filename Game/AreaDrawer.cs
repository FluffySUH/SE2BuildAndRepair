using System.Reflection;
using HarmonyLib;
using Keen.Game2.Client.GameSystems.UI3D;
using Keen.VRage.Library.Mathematics;
using SE2Core;

namespace SE2BuildAndRepair.Game;

/// <summary>Draws the work area of welders that have "Show area" on. The server says where, the client draws.</summary>
internal static class AreaDrawer
{
    public static Feature Feature = null!;

    private static MethodBase? _updateTransform;

    /// <summary>Replaced as a whole by the server, never changed.</summary>
    public static volatile OrientedBoundingBoxD[] Areas = [];

    private static readonly ColorSRGB Colour = new(80, 200, 255, 255);

    public static void Declare(Feature main) => Feature = Feature.Define("Show work area", f =>
        _updateTransform = f.NeedMethod(typeof(UI3DSessionComponent), "UpdateTransform"), main);

    public static void Install(Harmony harmony) =>
        harmony.Patch(_updateTransform, postfix: new HarmonyMethod(typeof(AreaDrawer), nameof(AfterUpdateTransform)));

    // Right after this method the game allows drawing for the rest of the frame.
    private static void AfterUpdateTransform(UI3DSessionComponent __instance)
    {
        var areas = Areas;
        if (areas.Length > 0)
            Feature.Run(() =>
            {
                foreach (var area in areas)
                    __instance.DrawSensorField(area, Colour, 3f, 0.1f, 0.02f, 0.04f);
            });
    }
}
