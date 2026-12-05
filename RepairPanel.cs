using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace SE2BuildAndRepair;

internal enum WelderState { Off, Stopped, Idle, Waiting, Working }

/// <summary>The short version: the welder's name without its tag, what it is up to and how much there is to do.</summary>
internal sealed record PanelNumbers(string Name, WelderState State, int Damaged = 0, int Projected = 0, int ToGrind = 0);

/// <summary>What the control panel shows about a welder. Plain data, so any thread may build it.</summary>
internal sealed record PanelView(PanelNumbers Numbers, bool On, WelderSettings Settings, StatusView Status, IReadOnlyList<(string Part, string Ordered)> Missing, bool CanOrder, string? Message)
{
    public bool SameStatusAs(PanelView other) => Numbers == other.Numbers && Status.SameAs(other.Status) && Missing.SequenceEqual(other.Missing)
        && CanOrder == other.CanOrder && Message == other.Message;
}

/// <summary>A welder's settings as they are when a click is handled, and the player's current paint colour.</summary>
internal sealed record PanelChange(bool On, WelderSettings Settings, Paint? PlayerPaint);

/// <summary>Works out the new settings. Runs on the server, so it only uses what it is given.</summary>
internal delegate (bool On, WelderSettings Settings) SettingsChange(PanelChange now);

/// <summary>The section under the welder's settings. UI thread only.</summary>
internal sealed class RepairPanel : StackPanel
{
    private static readonly string[] Tabs = ["Status", "Area", "Work", "Grind", "Items", "Priority"];
    private static readonly Color Accent = Color.FromRgb(120, 210, 255), Quiet = Color.FromRgb(190, 200, 210),
        Lit = Color.FromRgb(30, 95, 140), Dark = Color.FromRgb(38, 48, 58);

    private readonly Action<SettingsChange?> _click; // null: send the missing components to be built
    private PanelView? _shown;
    private int _tab, _shownTab = -1;
    private double _shownScale;

    private static double Scale => Settings.Current.PanelScale;

    public RepairPanel(Action<SettingsChange?> click)
    {
        _click = click;
        Spacing = 10;
        IsVisible = false;
    }

    public void Show(PanelView? view)
    {
        var before = _shown;
        _shown = view;
        IsVisible = view != null;
        if (view == null)
        {
            Children.Clear();
            return;
        }
        // Only draw again what changed, so buttons don't move or blink under the mouse.
        bool same = before != null && before.On == view.On && _tab == _shownTab && _shownScale == Scale
            && (view.On && _tab != 0 ? view.Settings.Equals(before.Settings) && view.Message == before.Message : view.SameStatusAs(before));
        if (same && Children.Count > 0)
            return;
        _shownTab = _tab;
        _shownScale = Scale;
        Children.Clear();
        Children.Add(Text("Build and repair", 18, Accent, FontWeight.Bold));
        Children.Add(Toggle("Use as build and repair system", view.On, now => (!now.On, now.Settings)));
        if (!view.On)
        {
            Children.Add(Text("Off. This is a normal welder.", 14, Quiet));
            return;
        }
        Children.Add(TabBar());
        switch (_tab)
        {
            case 1: ShowArea(view.Settings); break;
            case 2: ShowWork(view.Settings); break;
            case 3: ShowGrind(view.Settings); break;
            case 4: ShowItems(view.Settings); break;
            case 5: ShowPriority(view.Settings); break;
            default: ShowStatus(view); break;
        }
        if (view.Message != null)
            Children.Add(Text(view.Message, 14, Color.FromRgb(255, 215, 120)));
    }

    // ---- tabs -----------------------------------------------------------------------------

    private void ShowStatus(PanelView view)
    {
        foreach (string line in view.Status.Lines)
            Children.Add(Text(line, 15, Colors.White));
        if (view.Missing.Count > 0)
        {
            Children.Add(Text("Missing components", 16, Accent, FontWeight.Bold));
            foreach (var (part, ordered) in view.Missing)
                Children.Add(Row(Text(part, 15, Colors.White), Text(ordered, 14, Quiet)));
        }
        if (view.CanOrder)
            Children.Add(Button("Send to be built", Lit, () => _click(null)));
    }

    private void ShowArea(WelderSettings s)
    {
        Children.Add(Toggle("Show the area in the world", s.ShowArea, Set(x => x with { ShowArea = !x.ShowArea })));
        Children.Add(Note("Reach from the middle of the area, in metres. The area turns with the welder."));
        Children.Add(Stepper("Left and right", s.ReachX, (x, by) => x with { ReachX = Reach(x.ReachX + by) }));
        Children.Add(Stepper("Up and down", s.ReachY, (x, by) => x with { ReachY = Reach(x.ReachY + by) }));
        Children.Add(Stepper("Forward and back", s.ReachZ, (x, by) => x with { ReachZ = Reach(x.ReachZ + by) }));
        Children.Add(Note("Move the area away from the welder, in metres."));
        Children.Add(Stepper("To the right", s.OffsetX, (x, by) => x with { OffsetX = Offset(x.OffsetX + by) }));
        Children.Add(Stepper("Up", s.OffsetY, (x, by) => x with { OffsetY = Offset(x.OffsetY + by) }));
        // Forward is negative Z in the game.
        Children.Add(Stepper("Forward", -s.OffsetZ, (x, by) => x with { OffsetZ = Offset(x.OffsetZ - by) }));

        static int Reach(int value) => Math.Clamp(value, WelderSettings.MinReach, WelderSettings.MaxReach);
        static int Offset(int value) => Math.Clamp(value, -WelderSettings.MaxOffset, WelderSettings.MaxOffset);
    }

    private void ShowWork(WelderSettings s)
    {
        Children.Add(Choice("Work", s.Work, ["Weld, then grind", "Grind, then weld", "Only weld", "Only grind"], (x, v) => x with { Work = v }));
        Children.Add(Choice("Weld blocks", s.Weld, ["Completely", "Until they work", "Only place them"], (x, v) => x with { Weld = v }));
        Children.Add(Choice("Look for work", s.Search, ["In the whole area", "Only on its own ship"], (x, v) => x with { Search = v }));
        Children.Add(Toggle("Build projected blocks", s.Projections, Set(x => x with { Projections = !x.Projections })));
        Children.Add(Note("Blocks painted in this colour are left alone when welding:"));
        Children.Add(PaintRow(s.IgnoreColour, (x, p) => x with { IgnoreColour = p }));
        Children.Add(Button("Reset all settings", Dark, () => _click(static now => (now.On, new WelderSettings()))));
    }

    private void ShowGrind(WelderSettings s)
    {
        Children.Add(Note("Grinding destroys blocks. Nothing is ground down until you pick something here. Your own ship and other players are never ground down, except for your blocks in the grind colour."));
        Children.Add(Note("Grind blocks painted in this colour:"));
        Children.Add(PaintRow(s.GrindColour, (x, p) => x with { GrindColour = p }));
        Children.Add(Toggle("Grind grids without an owner", s.GrindUnowned, Set(x => x with { GrindUnowned = !x.GrindUnowned })));
        Children.Add(Toggle("Grind neutral grids", s.GrindNeutral, Set(x => x with { GrindNeutral = !x.GrindNeutral })));
        Children.Add(Toggle("Grind enemy grids", s.GrindHostile, Set(x => x with { GrindHostile = !x.GrindHostile })));
        Children.Add(Toggle("Only until blocks stop working", s.DisableOnly, Set(x => x with { DisableOnly = !x.DisableOnly })));
        Children.Add(Choice("Start with", s.Order, ["The nearest", "The farthest", "The smallest grid"], (x, v) => x with { Order = v }));
        if (s.Work == WorkMode.WeldOnly)
            Children.Add(Note("Grinding is off now, because Work is set to \"Only weld\"."));
    }

    private void ShowItems(WelderSettings s)
    {
        Children.Add(Toggle("Collect loose items", s.Collect, Set(x => x with { Collect = !x.Collect })));
        Children.Add(Toggle("Only collect when there is nothing else to do", s.CollectWhenIdle, Set(x => x with { CollectWhenIdle = !x.CollectWhenIdle })));
        Children.Add(Toggle("Empty the welder into storage", s.Push, Set(x => x with { Push = !x.Push })));
        Children.Add(Note("Collected items, and parts the work doesn't need, go to containers connected by conveyors."));
    }

    private void ShowPriority(WelderSettings s)
    {
        Children.Add(Note("Blocks higher in the list are welded first. Blocks that are off aren't welded."));
        for (int i = 0; i < s.Priorities.Count; i++)
        {
            int kind = s.Priorities[i].Class; // the list may have changed by the time the click is handled
            bool on = s.Priorities[i].On;
            var buttons = Buttons(
                Button("▲", Dark, () => _click(now => (now.On, now.Settings.Move(IndexOf(now.Settings, kind), -1)))),
                Button("▼", Dark, () => _click(now => (now.On, now.Settings.Move(IndexOf(now.Settings, kind), 1)))),
                Button(on ? "On" : "Off", on ? Lit : Dark, () => _click(now => (now.On, now.Settings.Switch(IndexOf(now.Settings, kind)))), 52));
            Children.Add(Row(Text($"{i + 1}. {WelderSettings.ClassNames[kind]}", 15, on ? Colors.White : Quiet), buttons));
        }

        static int IndexOf(WelderSettings settings, int kind) => settings.Priorities.Select(p => p.Class).ToList().IndexOf(kind);
    }

    // ---- parts ----------------------------------------------------------------------------

    private Control TabBar()
    {
        var bar = new WrapPanel { Margin = new Thickness(0, 4, 0, 4) };
        for (int i = 0; i < Tabs.Length; i++)
        {
            int tab = i;
            var button = Button(Tabs[i], i == _tab ? Lit : Dark, () =>
            {
                _tab = tab;
                Show(_shown);
            });
            button.Margin = new Thickness(0, 0, 6, 6);
            bar.Children.Add(button);
        }
        return bar;
    }

    private static SettingsChange Set(Func<WelderSettings, WelderSettings> change) => now => (now.On, change(now.Settings));

    private Control Toggle(string label, bool on, SettingsChange change) =>
        Row(Text(label, 15, Colors.White), Button(on ? "On" : "Off", on ? Lit : Dark, () => _click(change), 52));

    private Control Stepper(string label, int value, Func<WelderSettings, int, WelderSettings> change)
    {
        var number = Text(value.ToString(), 15, Colors.White);
        number.Width = 44 * Scale;
        number.TextAlignment = TextAlignment.Center;
        return Row(Text(label, 15, Colors.White), Buttons(
            Button("-", Dark, () => _click(Set(x => change(x, -WelderSettings.OffsetStep)))), number,
            Button("+", Dark, () => _click(Set(x => change(x, WelderSettings.OffsetStep))))));
    }

    /// <summary>One button that goes to the next value with every click.</summary>
    private Control Choice<T>(string label, T value, string[] names, Func<WelderSettings, T, WelderSettings> change) where T : struct, Enum
    {
        var values = Enum.GetValues<T>();
        int index = Array.IndexOf(values, value);
        var next = values[(index + 1) % values.Length];
        return Row(Text(label, 15, Colors.White), Button(names[index] + "  ›", Lit, () => _click(Set(x => change(x, next)))));
    }

    private Control PaintRow(Paint? paint, Func<WelderSettings, Paint?, WelderSettings> change)
    {
        var swatch = new Border { Width = 40 * Scale, Height = 26 * Scale, BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Quiet), VerticalAlignment = VerticalAlignment.Center };
        if (paint is { } p)
            swatch.Background = new SolidColorBrush(new HsvColor(1, p.H * 360.0 / 255, p.S / 255.0, p.V / 255.0).ToRgb());
        var parts = new List<Control>
        {
            swatch, Button("Use my paint colour", Lit, () => _click(now => (now.On, now.PlayerPaint is { } mine ? change(now.Settings, mine) : now.Settings))),
        };
        if (paint != null)
            parts.Add(Button("Clear", Dark, () => _click(Set(x => change(x, null)))));
        else
            parts.Add(Text("not set", 14, Quiet));
        var row = Buttons(parts.ToArray());
        row.HorizontalAlignment = HorizontalAlignment.Left;
        return row;
    }

    private static StackPanel Buttons(params Control[] parts)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.AddRange(parts);
        return row;
    }

    private static Control Row(Control left, Control right)
    {
        var row = new DockPanel();
        right.VerticalAlignment = left.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(right, Dock.Right);
        row.Children.Add(right);
        row.Children.Add(left);
        return row;
    }

    // A plain Border, not the game's themed Button, which draws at a fixed size.
    private static Border Button(string label, Color colour, Action click, double minWidth = 30)
    {
        var text = Text(label, 15, Colors.White, FontWeight.Bold);
        text.HorizontalAlignment = HorizontalAlignment.Center;
        var button = new Border
        {
            Background = new SolidColorBrush(colour),
            Padding = new Thickness(10 * Scale, 6 * Scale),
            MinWidth = minWidth * Scale,
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = text,
        };
        button.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            click();
        };
        return button;
    }

    private static TextBlock Note(string text) => Text(text, 14, Quiet);

    private static TextBlock Text(string text, double size, Color color, FontWeight weight = FontWeight.Normal) => new()
    {
        Text = text,
        FontSize = size * Scale,
        FontWeight = weight,
        Foreground = new SolidColorBrush(color),
        TextWrapping = TextWrapping.Wrap,
    };
}
