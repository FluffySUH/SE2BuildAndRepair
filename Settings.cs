using System.Text.Json;
using SE2Core;

namespace SE2BuildAndRepair;

/// <summary>
/// Tuning in %APPDATA%\SpaceEngineers2\BuildAndRepair\settings.json. Re-read when the file changes, so
/// numbers can be tried while playing.
/// </summary>
internal sealed record Settings
{
    /// <summary>Range in metres of a welder tagged just "[Repair]".</summary>
    public float DefaultRange { get; init; } = 50;
    /// <summary>Welding speed compared with the normal welder block.</summary>
    public float Speed { get; init; } = 1;
    /// <summary>How many blocks one welder works on at the same time.</summary>
    public int BlocksAtOnce { get; init; } = 4;
    /// <summary>Also build projected blocks, not only repair and finish existing ones.</summary>
    public bool BuildProjections { get; init; } = true;
    /// <summary>Size of the text and buttons in the control panel.</summary>
    public float PanelScale { get; init; } = 1.4f;

    public static volatile Settings Current = new();

    /// <summary>Set once at start, before the first <see cref="Refresh"/>.</summary>
    public static string Folder = "";

    private static string FilePath => Path.Combine(Folder, "settings.json");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private static DateTime _read;

    public static void Refresh()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(new Settings(), Json));
            }
            var changed = File.GetLastWriteTimeUtc(FilePath);
            if (changed == _read)
                return;
            _read = changed;
            var loaded = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Json) ?? new Settings();
            Current = loaded with
            {
                DefaultRange = Math.Clamp(loaded.DefaultRange, WelderSettings.MinReach, WelderSettings.MaxReach),
                Speed = Math.Clamp(loaded.Speed, 0.1f, 20),
                PanelScale = Math.Clamp(loaded.PanelScale, 0.5f, 3),
                BlocksAtOnce = Math.Clamp(loaded.BlocksAtOnce, 1, 20),
            };
            Log.Write($"Settings: {Current}");
        }
        catch (Exception ex)
        {
            Log.Write($"Could not read settings.json, keeping the previous values: {ex.Message}");
        }
    }
}
