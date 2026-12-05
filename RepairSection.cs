using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace SE2BuildAndRepair;

/// <summary>
/// What is under a welder's settings in the control panel: a short card that opens the window, or the older
/// panel with everything in place. The player can switch between the two. UI thread only.
/// </summary>
internal sealed class RepairSection : StackPanel
{
    private static bool _old; // which look is in use, until the game is closed

    private readonly RepairPanel _panel;
    private readonly RepairWindow _window;
    private PanelView? _view;
    private (bool Old, PanelNumbers Numbers)? _drawn;

    public RepairSection(Action<SettingsChange?> click)
    {
        _panel = new RepairPanel(click);
        _window = new RepairWindow(click);
        Margin = new Thickness(0, 16, 10, 0);
        Spacing = 10;
        IsVisible = false;
    }

    /// <summary>Null when no welder is selected.</summary>
    public void Show(PanelView? view)
    {
        _view = view;
        _window.Show(view);
        Draw();
    }

    private void Draw()
    {
        IsVisible = _view != null;
        _panel.Show(_old ? _view : null);
        if (_view is not { } view || _drawn == (_old, view.Numbers))
            return;
        bool same = _old && _drawn is { Old: true }; // the old panel draws itself
        _drawn = (_old, view.Numbers);
        if (same)
            return;
        Children.Clear();
        if (_old)
            Children.AddRange([_panel, Ui.Button("Use the new window", () => Use(false))]);
        else
            Children.Add(Card(view));
    }

    private Control Card(PanelView view)
    {
        var (word, colour) = RepairWindow.StateOf(view);
        var n = view.Numbers;
        string work = string.Join(", ", new[] { (n.Damaged, "to repair"), (n.Projected, "to build"), (n.ToGrind, "to grind") }.Where(x => x.Item1 > 0).Select(x => $"{x.Item1} {x.Item2}"));
        return Ui.CardOf("Build and repair",
            Ui.Text(work == "" ? word : $"{word}: {work}", 18, colour),
            Ui.Button("Open settings", Open, Ui.Accent, Ui.OnAccent, 20),
            Ui.Button("Use the old panel", () => Use(true), null, null, 16));
    }

    private void Open()
    {
        if (TopLevel.GetTopLevel(this) is { } top && OverlayLayer.GetOverlayLayer(top) is { } layer)
            _window.Open(layer);
    }

    private void Use(bool old)
    {
        _old = old;
        _window.Close();
        Draw();
    }
}
