using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Threading;
using SE2Core;

namespace SE2BuildAndRepair;

/// <summary>What one build and repair welder is doing. Plain data, so any thread may build it.</summary>
internal sealed record StatusView(string Title, IReadOnlyList<string> Lines)
{
    public const string ToRepair = "To repair or finish: ", ToBuild = "Projected blocks left: ", ToGrind = "To grind down: ";

    /// <summary>Whether a line only says how much work there is.</summary>
    public static bool IsCount(string line) => new[] { ToRepair, ToBuild, ToGrind }.Any(x => line.StartsWith(x, StringComparison.Ordinal));

    public bool SameAs(StatusView? other) => other != null && Title == other.Title && Lines.SequenceEqual(other.Lines);
}

/// <summary>The status box on the right, shown while the player looks at a build and repair welder.</summary>
internal static class StatusHud
{
    private static volatile StatusView? _shown;
    private static Border? _panel; // UI thread only, like everything below
    private static StackPanel? _stack;

    public static void Show(StatusView? view)
    {
        if (view == null ? _shown == null : view.SameAs(_shown))
            return;
        _shown = view;
        Dispatcher.UIThread.Post(() =>
        {
            try { Render(view); }
            catch (Exception ex) { Log.Write($"HUD error: {ex}"); }
        });
    }

    private static void Render(StatusView? view)
    {
        if (view == null)
        {
            if (_panel != null)
                _panel.IsVisible = false;
            return;
        }
        if (_panel?.Parent == null && !Create())
            return;
        _panel!.IsVisible = true;
        _stack!.Children.Clear();
        _stack.Children.Add(Text(view.Title, 16, Color.FromRgb(120, 210, 255), FontWeight.Bold));
        foreach (string line in view.Lines)
            _stack.Children.Add(Text(line, 14, Colors.White, FontWeight.Normal));
    }

    private static bool Create()
    {
        var window = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        var layer = window == null ? null : OverlayLayer.GetOverlayLayer(window);
        if (layer == null)
            return false;
        _stack = new StackPanel { Spacing = 4 };
        _panel = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(190, 8, 14, 22)),
            Padding = new Thickness(12, 8),
            MaxWidth = 380,
            IsHitTestVisible = false,
            Child = _stack,
        };
        Canvas.SetRight(_panel, 24);
        Canvas.SetTop(_panel, 160);
        layer.Children.Add(_panel);
        return true;
    }

    private static TextBlock Text(string text, double size, Color color, FontWeight weight) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = weight,
        Foreground = new SolidColorBrush(color),
        TextWrapping = TextWrapping.Wrap,
    };
}
