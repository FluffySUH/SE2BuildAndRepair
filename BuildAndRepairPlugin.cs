using Keen.VRage.Core;
using Keen.VRage.Core.Plugins;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2BuildAndRepair;

/// <summary>
/// SE2 prototype: BuildAndRepair.
///
/// A welder block set up as a build and repair system repairs, finishes, builds and grinds blocks and
/// collects loose items in an area around it, with parts from its conveyor network.
///
/// Layout (keeps game updates cheap - see the skill's "Surviving game updates"):
///   Game\      the ONLY code that touches the game: feature declarations + hooks (Game\Hooks.cs)
///              and reads/writes of game state. A game update means fixing this folder.
///   *.cs       the prototype's own logic, on plain data. No Keen.* namespaces except math.
///   SE2Core\   shared core, vendored from the skill (log, sessions, features, compat). Don't edit.
///
/// Load: SpaceEngineers2.exe "-plugins:C:\path\to\SE2BuildAndRepair.dll"
/// Log:  %APPDATA%\SpaceEngineers2\BuildAndRepair\BuildAndRepair*.log
/// </summary>
public class BuildAndRepairPlugin : IPlugin, IDisposable
{
    private readonly Timer _timer;
    private bool _installed;
    private int _tickQueued;
    private volatile bool _disposed;

    public BuildAndRepairPlugin(PluginHost host)
    {
        // Keep the constructor tiny. The game relaunches itself once at startup, so this runs in
        // a bootstrapper process too, long before the engine or Avalonia exist. Never patch,
        // bind ports or touch game/Avalonia types here.
        _timer = new Timer(_ => Pump(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1));
    }

    private void Pump()
    {
        try
        {
            // Only the process that brings up the engine gets past this check.
            if (!_disposed && VRageCore.HasValue)
            {
                if (!_installed)
                {
                    _installed = true;
                    // Opened here, not in the constructor: the game's bootstrapper process often ends before this.
                    Log.Init("BuildAndRepair");
                    DeleteOldLogs();
                    Log.Write("Plugin loaded.");
                    // Follows the game's -appData: argument; by default %APPDATA%\SpaceEngineers2.
                    string data = Path.Combine(Singleton<VRageCore>.Instance.AppDataPath, "BuildAndRepair");
                    Settings.Folder = data;
                    // Declares every feature, checks all its game hooks/members exist, then patches
                    // only the features that are complete. Logs one ON/OFF line per feature.
                    try
                    {
                        var harmony = new HarmonyLib.Harmony("se2.buildandrepair");
                        Feature.InstallAll(harmony);
                        global::SE2BuildAndRepair.Game.Hooks.Install(harmony);
                    }
                    catch (Exception ex) { Log.Write($"Install failed: {ex}"); }
                }

                // Game state is only safe to touch on the engine thread: queue a 1 Hz tick there.
                if (Interlocked.CompareExchange(ref _tickQueued, 1, 0) == 0)
                {
                    Singleton<VRageCore>.Instance.UpdateQueue.Enqueue(() =>
                    {
                        Interlocked.Exchange(ref _tickQueued, 0);
                        if (_disposed)
                            return;
                        try { Sessions.Refresh(); }
                        catch (Exception ex) { Log.Write($"Session refresh failed: {ex.Message}"); }
                        global::SE2BuildAndRepair.Game.Hooks.Tick();
                    });
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Pump error: {ex.Message}");
        }
        if (_installed)
            Log.Flush(); // before the log is open, flushing would drop the lines
    }

    /// <summary>Keeps the newest logs only. Touches nothing but this plugin's own log files.</summary>
    private static void DeleteOldLogs()
    {
        const int keep = 10;
        try
        {
            if (Path.GetDirectoryName(Log.Path) is { } folder)
                foreach (var old in new DirectoryInfo(folder).GetFiles("BuildAndRepair_*.log").OrderByDescending(x => x.LastWriteTimeUtc).Skip(keep))
                    old.Delete();
        }
        catch (Exception ex) { Log.Write($"Could not delete old logs: {ex.Message}"); }
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Dispose();
        Log.Close();
    }
}
