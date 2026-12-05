using System.Collections.Concurrent;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Threading;
using Keen.Game2.Client.UI.TerminalScreen.ControlPanel;
using Keen.Game2.Client.UI.TerminalScreen.ControlPanel.Views;
using Keen.VRage.Multiplayer.SecureIds;
using SE2Core;

namespace SE2BuildAndRepair.Game;

/// <summary>A click on a welder's section. Without a change it is "send to be built".</summary>
internal sealed record PanelClick(EntityId Block, SettingsChange? Change);

/// <summary>
/// Adds a section under the block settings in the terminal's control panel. The UI thread only notes
/// which block is selected and what was clicked; <see cref="Repairer"/> reads that on the server.
/// </summary>
internal static class ControlPanelSection
{
    public static Feature Feature = null!;

    public static readonly ConcurrentQueue<PanelClick> Clicks = new();

    private static FieldInfo? _inspected;
    private static volatile object? _selected; // a boxed EntityId, so it can be volatile
    private static RepairSection? _panel;        // UI thread only

    public static EntityId? Selected => _selected as EntityId?;

    public static void Declare(Feature main)
    {
        Feature = Feature.Define("Control panel section", f =>
        {
            f.Postfix(typeof(BlockControlsScreen), "InitializeComponent", typeof(ControlPanelSection), nameof(AfterInitialize));
            _inspected = f.NeedField(typeof(ControlPanelViewModel), "_inspectedBlocks");
        }, main);
    }

    /// <summary>Server. Shows what is known about the selected block, or hides the section.</summary>
    public static void Publish(EntityId block, PanelView? view) => Dispatcher.UIThread.Post(() => Feature.Run(() =>
    {
        if (Selected is { } selected && selected.Equals(block))
            _panel?.Show(view);
    }));

    private static void AfterInitialize(BlockControlsScreen __instance) => Feature.Run(() => AddTo(__instance));

    private static void AddTo(BlockControlsScreen screen)
    {
        var scroller = (screen.Content as Grid)?.Children.OfType<ScrollViewer>().FirstOrDefault();
        if (scroller?.Content is not Control settings)
        {
            Log.Write("Control panel: the block settings list wasn't found, so the repair section is left out.");
            return;
        }
        var panel = new RepairSection(change =>
        {
            if (Selected is { } block)
                Clicks.Enqueue(new PanelClick(block, change));
        });
        scroller.Content = null;
        scroller.Content = new StackPanel { Children = { settings, panel } };

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_, _) => Feature.Run(() => Follow(screen, panel));
        screen.AttachedToVisualTree += (_, _) => timer.Start();
        screen.DetachedFromVisualTree += (_, _) =>
        {
            timer.Stop();
            if (ReferenceEquals(_panel, panel))
            {
                _panel = null;
                _selected = null;
            }
            panel.Show(null);
        };
    }

    private static void Follow(BlockControlsScreen screen, RepairSection panel)
    {
        EntityId? selected = screen.IsEffectivelyVisible && screen.DataContext is ControlPanelViewModel model
            && _inspected!.GetValue(model) is List<ControlPanelEntityViewModel> { Count: 1 } blocks ? blocks[0].Model.EntityId : null;
        if (ReferenceEquals(_panel, panel) && Equals(selected, Selected))
            return;
        _panel = panel;
        _selected = selected;
        panel.Show(null); // until the server has answered for the new block
    }
}
