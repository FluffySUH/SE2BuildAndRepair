using System.Reflection;
using HarmonyLib;
using Keen.Game2.Simulation.GameSystems.BlockPlacement;
using Keen.Game2.Simulation.GameSystems.BlockPlacement.Projections;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.Player;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Library.Mathematics;
using SE2Core;

namespace SE2BuildAndRepair.Game;

/// <summary>
/// The welder block's private abilities. Using the game's own steps keeps its rules: parts come from the
/// welder's inventory and conveyors, and placement, ownership and block limits are checked as usual.
/// </summary>
internal static class Welder
{
    private delegate (bool Success, bool IsBlockedByCrafting) WeldMethod(IntegrityToolComponent tool, CubeBlockComponent block, float amount);
    private delegate (bool Success, BuildResultEnum? Result, bool CraftingBlocked) PlaceMethod(IntegrityToolComponent tool, ProjectionSourceComponent projection, ProjectionSourceComponent.ChildRef block);
    private delegate void EffectMethod(IntegrityToolComponent tool, bool changedBuildProgress, Vector3D? point, Vector3? normal, float amount);

    private delegate bool GrindMethod(IntegrityToolComponent tool, CubeBlockComponent block, float change);
    private delegate void SpillMethod(IntegrityToolComponent tool);

    private static GrindMethod? _grind;
    private static SpillMethod? _spill;
    private static WeldMethod? _weld;
    private static PlaceMethod? _place;
    private static EffectMethod? _effect;
    private static FieldInfo? _requester, _owner, _modifier, _gameMode, _rules;

    public static void Declare(Feature f)
    {
        var tool = typeof(IntegrityToolComponent);
        _requester = f.NeedField(tool, "_itemRequester");
        _owner = f.NeedField(tool, "_owner");
        _modifier = f.NeedField(tool, "_integrityModifier");
        _gameMode = f.NeedField(tool, "_gameMode");
        _rules = f.NeedField(tool, "_gameplayRules");
        var grind = f.NeedMethod(tool, "TryGrind");
        var spill = f.NeedMethod(tool, "SpawnDeferredItemsIfNeeded");
        var weld = f.NeedMethod(tool, "TryWeld");
        var place = f.NeedMethod(tool, "TryMaterializeBlock");
        var effect = f.NeedMethod(tool, "IntegrityToolIsChangingBlock");
        f.Need("welding and grinding methods with the expected parameters", () =>
        {
            _weld = AccessTools.MethodDelegate<WeldMethod>((MethodInfo)weld!);
            _place = AccessTools.MethodDelegate<PlaceMethod>((MethodInfo)place!);
            _effect = AccessTools.MethodDelegate<EffectMethod>((MethodInfo)effect!);
            _grind = AccessTools.MethodDelegate<GrindMethod>((MethodInfo)grind!);
            _spill = AccessTools.MethodDelegate<SpillMethod>((MethodInfo)spill!);
            return true;
        });
    }

    public static void Weld(IntegrityToolComponent tool, CubeBlockComponent block, float amount) => _weld!(tool, block, amount);

    /// <summary>The parts go into the welder. <paramref name="change"/> is negative.</summary>
    public static bool Grind(IntegrityToolComponent tool, CubeBlockComponent block, float change) => _grind!(tool, block, change);

    /// <summary>Drops the parts that didn't fit, as the game's grinder does.</summary>
    public static void SpillOverflow(IntegrityToolComponent tool) => _spill!(tool);

    /// <summary>False in safe zones and wherever else the game forbids it.</summary>
    public static bool MayChange(IntegrityToolComponent tool, CubeBlockComponent block, float change)
    {
        var context = new IGameplayRules.IntegrityChangeContext { Target = block.Entity, ChangeAmount = change };
        return (_rules!.GetValue(tool) as IGameplayRules)?.CanChangeIntegrity(in context).Allowed != false;
    }

    /// <summary>A null result means it would fit, but the first part isn't here yet.</summary>
    public static (bool Placed, BuildResultEnum? Refused) Place(IntegrityToolComponent tool, ProjectionSourceComponent projection, ProjectionSourceComponent.ChildRef block)
    {
        var (success, result, _) = _place!(tool, projection, block);
        return success && result == BuildResultEnum.Success ? (true, null) : (false, result);
    }

    public static void Sparks(IntegrityToolComponent tool, float amount) => _effect!(tool, true, null, null, amount);

    public static void SendRequests(IntegrityToolComponent tool) => (_requester!.GetValue(tool) as IItemRequester)?.CommitRequestBatch();

    public static IdentityId OwnerOf(IntegrityToolComponent tool) => ((IOwnerProvider)_owner!.GetValue(tool)!).Owner;

    public static bool IsCreative(IntegrityToolComponent tool) => _gameMode!.GetValue(tool) is IGameMode mode && mode.IsCreative(tool.Entity.GetSession().SessionComponents);

    public static float WorldSpeed(IntegrityToolComponent tool) => (_modifier!.GetValue(tool) as IIntegrityToolModifier)?.IntegrityMultiplier ?? 1;
}
