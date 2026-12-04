using System.Reflection;
using HarmonyLib;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Scenes;
using SE2Core;

namespace SE2BuildAndRepair.Game;

/// <summary>
/// The welder block's own work step is replaced, but only for welders set up as a build and repair system, and
/// the server scene's tick does the searching and the status box.
/// </summary>
[FeatureDeclarations]
internal static class Hooks
{
    public static Feature Main = null!;

    private static MethodBase? _applyChange, _sceneTick;
    private static Session? _world;
    private static IdentityId? _player;

    public static void Declare()
    {
        Main = Feature.Define("Build and repair", f =>
        {
            _applyChange = f.NeedMethod(typeof(IntegrityToolComponent), "ApplyChange");
            _sceneTick = f.NeedMethod(typeof(Scene), "Tick");
            Welder.Declare(f);
        });
        ControlPanelSection.Declare(Main);
        AreaDrawer.Declare(Main);
    }

    /// <summary>
    /// Installs the hooks that run every tick, once, after the features are checked. They are plain Harmony
    /// patches on purpose: f.Prefix and f.Postfix also add a finalizer, and that cuts the stack trace of every
    /// exception the game or another plugin throws in there. Our own code catches its own errors.
    /// </summary>
    public static void Install(Harmony harmony)
    {
        if (Main.On)
        {
            harmony.Patch(_sceneTick, postfix: new HarmonyMethod(typeof(Hooks), nameof(AfterSceneTick)));
            harmony.Patch(_applyChange, prefix: new HarmonyMethod(typeof(Hooks), nameof(BeforeApplyChange)));
        }
        if (AreaDrawer.Feature.On)
            AreaDrawer.Install(harmony);
        Log.Write("Hooks installed.");
    }

    /// <summary>Engine thread, 1 Hz.</summary>
    public static void Tick() => Main.Run(() =>
    {
        Settings.Refresh();
        _player = Sessions.Client?.SessionComponents.TryGet<ClientPlayersSessionComponent>()?.LocalPlayerIdentity;
        if (Sessions.Server == null && _world != null)
        {
            _world = null; // don't keep the old world in memory
            Repairer.Reset();
        }
    });

    /// <summary>Server, every tick of every switched-on welder or grinder. False only for build and repair welders.</summary>
    private static bool BeforeApplyChange(IntegrityToolComponent __instance) =>
        !Main.Run(() => Repairer.TryWork(__instance), false);

    private static void AfterSceneTick(Scene __instance) => Main.Run(() => ServerTick(__instance));

    private static void ServerTick(Scene scene)
    {
        var server = Sessions.Server;
        if (server == null || !ReferenceEquals(server.Scene, scene))
            return;
        if (!ReferenceEquals(_world, server))
        {
            _world = server;
            Repairer.Reset();
        }
        Repairer.AfterTick(server, _player);
    }
}
