using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace SE2BuildAndRepair;

/// <summary>
/// The settings of one welder in a window of their own, over the terminal. It is designed for a screen of
/// 1080 high and scaled to the real one. UI thread only.
/// </summary>
internal sealed class RepairWindow
{
    private const double DesignWidth = 1180, DesignHeight = 800;
    private const int Overview = 0, AreaPage = 1, Welding = 2, Grinding = 3, ItemsPage = 4;
    private static readonly string[] Pages = ["Overview", "Work area", "Welding", "Grinding", "Items", "Priority"];

    private readonly Action<SettingsChange?> _click; // null: send the missing components to be built
    private readonly Panel _root;                     // covers the screen and takes clicks next to the window
    private readonly Viewbox _scaled;
    private readonly StackPanel _rail = new() { Margin = new Thickness(0, 14) };
    private readonly Border _head = new(), _foot = new();
    private readonly ScrollViewer _page;
    private PanelView? _view, _drawn;
    private int _current, _drawnPage = -1;
    private bool _dragging, _askReset;

    public RepairWindow(Action<SettingsChange?> click)
    {
        _click = click;
        _page = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("220,*"), RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        var rail = new Border { Background = Ui.Brush(Ui.Rail), Child = _rail };
        Grid.SetColumnSpan(_head, 2);
        Grid.SetRow(rail, 1);
        Grid.SetRowSpan(rail, 2);
        Grid.SetRow(_page, 1);
        Grid.SetColumn(_page, 1);
        Grid.SetRow(_foot, 2);
        Grid.SetColumn(_foot, 1);
        body.Children.AddRange([_head, rail, _page, _foot]);
        var window = new Border
        {
            Width = DesignWidth,
            Height = DesignHeight,
            Background = Ui.Brush(Ui.Back),
            BorderBrush = Ui.Brush(Ui.Line),
            BorderThickness = new Thickness(1),
            Child = body,
        };
        window.PointerPressed += (_, e) => e.Handled = true;
        _scaled = new Viewbox { Child = window, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _root = new Panel { Background = Ui.Brush(Color.FromArgb(130, 0, 0, 0)) };
        _root.Children.Add(_scaled);
        _root.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            Close();
        };
        _root.PointerWheelChanged += (_, e) => e.Handled = true; // don't scroll the terminal behind it
    }

    public void Open(OverlayLayer layer)
    {
        Close();
        _drawn = null;
        _drawnPage = -1;
        _askReset = false;
        layer.Children.Add(_root);
        Fit();
        Draw();
    }

    public void Close()
    {
        _dragging = false;
        (_root.Parent as Panel)?.Children.Remove(_root);
    }

    /// <summary>Null closes it: another block was selected or the terminal was left.</summary>
    public void Show(PanelView? view)
    {
        _view = view;
        if (view == null)
            Close();
        if (_root.Parent == null)
            return;
        Fit();
        Draw();
    }

    public void Turn(int page)
    {
        _current = page;
        _askReset = false;
        Draw();
    }

    public static (string Word, Color Colour) StateOf(PanelView view) => view.Numbers.State switch
    {
        WelderState.Working => ("Working", Ui.Accent),
        WelderState.Waiting => ("Waiting", Ui.Warn),
        WelderState.Idle => ("Nothing to do", Ui.Quiet),
        WelderState.Stopped => ("Not running", Ui.Danger),
        _ => ("Off. This is a normal welder.", Ui.Quiet),
    };

    private void Fit()
    {
        if (TopLevel.GetTopLevel(_root) is not { } top)
            return;
        var screen = top.ClientSize; // not the layer's size: that is zero until something has been in it
        _root.Width = screen.Width;
        _root.Height = screen.Height;
        double scale = Math.Min(screen.Height / 1080, screen.Width / (DesignWidth + 40));
        _scaled.Width = DesignWidth * scale;
        _scaled.Height = DesignHeight * scale;
    }

    /// <summary>Draws again only what changed, so nothing moves under the mouse.</summary>
    private void Draw()
    {
        if (_view is not { } view || _dragging)
            return;
        var before = _drawn;
        bool turned = _drawnPage != _current;
        if (before == null || before.On != view.On || before.Numbers.Name != view.Numbers.Name || before.Numbers.State != view.Numbers.State)
            _head.Child = Head(view);
        if (before == null || turned || before.Settings.MayGrind != view.Settings.MayGrind)
            DrawRail(view);
        if (before == null || turned || before.On != view.On || !before.Settings.Equals(view.Settings) || _current == Overview && !view.SameStatusAs(before))
            DrawPage(view);
        if (turned)
            _page.Offset = default;
        if (before == null || before.Message != view.Message)
            _foot.Child = view.Message == null ? null : new Border { Background = Ui.Brush(Ui.Card), Padding = new Thickness(26, 12), Child = Ui.Text(view.Message, 16, Ui.Warn) };
        _drawn = view;
        _drawnPage = _current;
    }

    private void Set(Func<WelderSettings, WelderSettings> change) => _click(now => (now.On, change(now.Settings)));

    // ---- frame ----------------------------------------------------------------------------

    private Control Head(PanelView view)
    {
        var (word, colour) = StateOf(view);
        var dot = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(6), Background = Ui.Brush(colour) };
        var name = Ui.Text(view.Numbers.Name, 25, Ui.Ink, true);
        name.TextWrapping = TextWrapping.NoWrap;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var power = Ui.Button(view.On ? "Turn off" : "Turn on", () => _click(now => (!now.On, now.Settings)), view.On ? Ui.Raised : Ui.Accent, view.On ? Ui.Ink : Ui.OnAccent);
        return new Border
        {
            Padding = new Thickness(26, 14),
            BorderBrush = Ui.Brush(Ui.Line),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = Ui.Between(Ui.Column(2, name, Ui.Across(9, dot, Ui.Text(word, 16, colour))), Ui.Across(10, power, Ui.Button("Close", Close))),
        };
    }

    private void DrawRail(PanelView view)
    {
        _rail.Children.Clear();
        for (int i = 0; i < Pages.Length; i++)
        {
            int page = i;
            bool here = i == _current;
            Control label = Ui.Text(Pages[i], 18, here ? Ui.Ink : Ui.Quiet, here);
            if (i == Grinding && view.Settings.MayGrind)
                label = Ui.Between(label, Ui.Text("on", 15, Ui.Danger, true));
            _rail.Children.Add(Ui.Clickable(new Border
            {
                Background = here ? Ui.Brush(Ui.Back) : Brushes.Transparent,
                BorderBrush = here ? Ui.Brush(Ui.Accent) : Brushes.Transparent,
                BorderThickness = new Thickness(4, 0, 0, 0),
                Padding = new Thickness(22, 14),
                Child = label,
            }, () => Turn(page)));
        }
    }

    private void DrawPage(PanelView view)
    {
        var s = view.Settings;
        Control page = !view.On ? Off() : _current switch
        {
            AreaPage => Area(s),
            Welding => Weld(s),
            Grinding => Grind(s),
            ItemsPage => Items(s),
            Overview => Summary(view),
            _ => PriorityList(s),
        };
        page.Margin = new Thickness(26, 20);
        page.VerticalAlignment = VerticalAlignment.Top;
        _page.Content = page;
    }

    // ---- pages ----------------------------------------------------------------------------

    private Control Off() => Ui.CardOf("This is a normal welder now",
        Ui.Text("Turn it on to let it repair, build and grind the blocks around it by itself, with parts from its conveyor network. Its settings are kept.", 17, Ui.Quiet),
        Ui.Button("Turn on", () => _click(now => (true, now.Settings)), Ui.Accent, Ui.OnAccent));

    private Control Summary(PanelView view)
    {
        var n = view.Numbers;
        var page = Ui.Column(14, Ui.Columns(14,
            Tile(n.Damaged, "to repair or finish", Ui.Accent), Tile(n.Projected, "to build", Ui.Accent),
            Tile(n.ToGrind, "to grind down", Ui.Danger), Tile(view.Missing.Count, "kinds of parts missing", Ui.Warn)));
        // The tiles already say how much there is to do.
        var lines = view.Status.Lines.Where(l => !StatusView.IsCount(l)).Select(l => (Control)Ui.Text(l)).ToArray();
        if (lines.Length > 0)
            page.Children.Add(Ui.CardOf("Right now", lines));
        if (view.Missing.Count > 0)
        {
            Control title = Ui.Text("Missing components", 19, Ui.Ink, true);
            if (view.CanOrder)
                title = Ui.Between(title, Ui.Button("Send to be built", () => _click(null), Ui.Accent, Ui.OnAccent));
            page.Children.Add(Ui.CardOf(null, [title, .. view.Missing.Select(m => Ui.Between(Ui.Text(m.Part), Ui.Text(m.Ordered, 16, Ui.Accent)))]));
        }
        return page;
    }

    private static Control Tile(int count, string label, Color colour) => new Border
    {
        Background = Ui.Brush(Ui.Card),
        Padding = new Thickness(18, 10),
        Child = Ui.Column(0, Ui.Text(count.ToString(), 38, count > 0 ? colour : Ui.Quiet, true), Ui.Text(label, 16, Ui.Quiet)),
    };

    private Control Area(WelderSettings s)
    {
        int[] sizes = [25, 50, 100, 150];
        int size = s.ReachX == s.ReachY && s.ReachY == s.ReachZ ? Array.IndexOf(sizes, s.ReachX) : -1;
        double far = new[] { Math.Abs(s.OffsetX) + s.ReachX, Math.Abs(s.OffsetY) + s.ReachY, Math.Abs(s.OffsetZ) + s.ReachZ }.Max();
        var page = new Grid { ColumnDefinitions = new ColumnDefinitions("*,290") };
        var pictures = Ui.Column(14, Ui.CardOf("From above", Map(s.OffsetX, s.OffsetZ, s.ReachX, s.ReachZ, far)), Ui.CardOf("From behind", Map(s.OffsetX, -s.OffsetY, s.ReachX, s.ReachY, far)),
            Ui.Text("The white square is the welder. Seen from above, forward is up.", 15, Ui.Quiet));
        pictures.Margin = new Thickness(14, 0, 0, 0);
        Grid.SetColumn(pictures, 1);
        page.Children.AddRange([Ui.Column(14,
            Ui.CardOf(null, Ui.Switch("Show the area in the world", "It turns with the welder.", s.ShowArea, () => Set(x => x with { ShowArea = !x.ShowArea }))),
            Ui.CardOf("Reach in each direction",
                Ui.Choice(null, sizes.Select(x => $"{x} m").ToList(), size, i => Set(x => x with { ReachX = sizes[i], ReachY = sizes[i], ReachZ = sizes[i] })),
                Reach("Left and right", s.ReachX, (x, by) => x with { ReachX = InReach(x.ReachX + by) }),
                Reach("Up and down", s.ReachY, (x, by) => x with { ReachY = InReach(x.ReachY + by) }),
                Reach("Forward and back", s.ReachZ, (x, by) => x with { ReachZ = InReach(x.ReachZ + by) })),
            // Forward is negative Z in the game.
            Ui.CardOf("Move the area away from the welder",
                Offset("To the right", s.OffsetX, (x, by) => x with { OffsetX = InOffset(x.OffsetX + by) }),
                Offset("Up", s.OffsetY, (x, by) => x with { OffsetY = InOffset(x.OffsetY + by) }),
                Offset("Forward", -s.OffsetZ, (x, by) => x with { OffsetZ = InOffset(x.OffsetZ - by) }))), pictures]);
        return page;

        Control Reach(string label, int value, Func<WelderSettings, int, WelderSettings> change) =>
            Ui.Slider(label, value, WelderSettings.MinReach, WelderSettings.MaxReach, 5, Hold, by => Set(x => change(x, by)));
        Control Offset(string label, int value, Func<WelderSettings, int, WelderSettings> change) =>
            Ui.Slider(label, value, -WelderSettings.MaxOffset, WelderSettings.MaxOffset, WelderSettings.OffsetStep, Hold, by => Set(x => change(x, by)));
        static int InReach(int value) => Math.Clamp(value, WelderSettings.MinReach, WelderSettings.MaxReach);
        static int InOffset(int value) => Math.Clamp(value, -WelderSettings.MaxOffset, WelderSettings.MaxOffset);
    }

    /// <summary>While a bar is dragged nothing is drawn again, or it would be pulled away from the mouse.</summary>
    private void Hold(bool dragging)
    {
        _dragging = dragging;
        if (!dragging)
            Draw();
    }

    /// <summary>The area and the welder (the white square), to scale.</summary>
    private static Control Map(int right, int down, int halfWidth, int halfHeight, double far)
    {
        const double width = 250, height = 190;
        double scale = (height / 2 - 4) / far;
        var map = new Canvas { Width = width, Height = height, HorizontalAlignment = HorizontalAlignment.Center };
        var accent = Ui.Accent;
        Put(new Border { Background = Ui.Brush(Color.FromArgb(50, accent.R, accent.G, accent.B)), BorderBrush = Ui.Brush(accent), BorderThickness = new Thickness(2) },
            right, down, Math.Max(3, halfWidth * scale), Math.Max(3, halfHeight * scale));
        Put(new Border { Background = Ui.Brush(Ui.Ink) }, 0, 0, 5, 5);
        return map;

        void Put(Border box, double x, double y, double halfX, double halfY)
        {
            box.Width = 2 * halfX;
            box.Height = 2 * halfY;
            Canvas.SetLeft(box, width / 2 + x * scale - halfX);
            Canvas.SetTop(box, height / 2 + y * scale - halfY);
            map.Children.Add(box);
        }
    }

    private Control Weld(WelderSettings s) => Ui.Column(14,
        Ui.CardOf("What to do",
            Ui.Choice("Order of work", ["Weld, then grind", "Grind, then weld", "Only weld", "Only grind"], (int)s.Work, i => Set(x => x with { Work = (WorkMode)i })),
            Ui.Choice("Weld blocks", ["Completely", "Until they work", "Only place them"], (int)s.Weld, i => Set(x => x with { Weld = (WeldMode)i })),
            Ui.Choice("Look for work", ["In the whole area", "Only on its own ship"], (int)s.Search, i => Set(x => x with { Search = (SearchMode)i }))),
        Ui.CardOf(null, Ui.Switch("Build projected blocks", "When this is off, it only repairs and finishes blocks that are already there.", s.Projections, () => Set(x => x with { Projections = !x.Projections }))),
        PaintCard("Leave a colour alone", "Blocks painted in this colour aren't welded.", s.IgnoreColour, (x, p) => x with { IgnoreColour = p }));

    private Control Grind(WelderSettings s)
    {
        string state = s.Work == WorkMode.WeldOnly ? "Grinding is off, because the order of work is set to \"Only weld\"."
            : s.MayGrind ? "Grinding is on. It destroys the blocks you choose here."
            : "Grinding is off until you choose something here.";
        return Ui.Column(14,
            Ui.CardOf(null, Ui.Column(4, Ui.Text(state, 19, s.MayGrind ? Ui.Danger : Ui.Ink, true),
                Ui.Text("Other players' grids are never ground down. On your own ship, only blocks in the grind colour are.", 16, Ui.Quiet))),
            PaintCard("Grind a colour", "Blocks painted in this colour are ground down.", s.GrindColour, (x, p) => x with { GrindColour = p }),
            Ui.CardOf("Grind whole grids",
                Ui.Switch("Without an owner", null, s.GrindUnowned, () => Set(x => x with { GrindUnowned = !x.GrindUnowned })),
                Ui.Switch("Neutral", null, s.GrindNeutral, () => Set(x => x with { GrindNeutral = !x.GrindNeutral })),
                Ui.Switch("Enemy", null, s.GrindHostile, () => Set(x => x with { GrindHostile = !x.GrindHostile }))),
            Ui.CardOf("How to grind",
                Ui.Choice("How far", ["Down to nothing", "Until blocks stop working"], s.DisableOnly ? 1 : 0, i => Set(x => x with { DisableOnly = i == 1 })),
                Ui.Choice("Start with", ["The nearest", "The farthest", "The smallest grid"], (int)s.Order, i => Set(x => x with { Order = (GrindOrder)i }))));
    }

    private Control Items(WelderSettings s) => Ui.Column(14,
        Ui.CardOf("Loose items",
            Ui.Switch("Collect loose items", "They go to connected containers. Dropped backpacks count too, including your own.", s.Collect, () => Set(x => x with { Collect = !x.Collect })),
            Ui.Switch("Only when there is nothing else to do", null, s.CollectWhenIdle, () => Set(x => x with { CollectWhenIdle = !x.CollectWhenIdle }))),
        Ui.CardOf("The welder's own inventory",
            Ui.Switch("Empty it into storage", "Parts that the work still needs stay in the welder.", s.Push, () => Set(x => x with { Push = !x.Push }))),
        Ui.CardOf("Start over", Ui.Between(Ui.Text("Puts every setting of this welder back to how it was at first.", 16, Ui.Quiet), _askReset
            ? Ui.Button("Yes, reset everything", () => Ask(false, true), Ui.Danger, Ui.Rail)
            : Ui.Button("Reset all settings", () => Ask(true, false)))));

    private void Ask(bool ask, bool reset)
    {
        _askReset = ask;
        if (reset)
            Set(_ => WelderSettings.ForRange(Settings.Current.DefaultRange));
        if (_view is { } view)
            DrawPage(view);
    }

    private Control PriorityList(WelderSettings s)
    {
        int half = (s.Priorities.Count + 1) / 2;
        var rows = s.Priorities.Select((p, i) => Row(p, i + 1)).ToList();
        return Ui.Column(14, Ui.Text("Blocks higher in the list are welded first. Blocks that are off aren't welded at all.", 17, Ui.Quiet),
            Ui.Columns(14, Ui.CardOf(null, Ui.Column(8, rows.Take(half).ToArray())), Ui.CardOf(null, Ui.Column(8, rows.Skip(half).ToArray()))));

        Control Row(Priority priority, int rank)
        {
            int kind = priority.Class;
            var number = Ui.Text($"{rank}", 16, Ui.Quiet);
            number.Width = 24;
            var name = Ui.Text(WelderSettings.ClassNames[kind], 17, priority.On ? Ui.Ink : Ui.Quiet);
            return Ui.Between(Ui.Across(8, number, name), Ui.Across(6, Small("▲", 40, x => x.Move(Find(x, kind), -1)), Small("▼", 40, x => x.Move(Find(x, kind), 1)),
                Small(priority.On ? "On" : "Off", 56, x => x.Switch(Find(x, kind)), priority.On)));
        }

        Control Small(string label, double width, Func<WelderSettings, WelderSettings> change, bool lit = false)
        {
            var button = Ui.Button(label, () => Set(change), lit ? Ui.Accent : Ui.Raised, lit ? Ui.OnAccent : Ui.Ink, 15);
            button.Padding = new Thickness(0, 8);
            button.Width = width;
            return button;
        }

        // The list may have changed by the time the click is handled.
        static int Find(WelderSettings settings, int kind)
        {
            for (int i = 0; i < settings.Priorities.Count; i++)
                if (settings.Priorities[i].Class == kind)
                    return i;
            return 0;
        }
    }

    private Control PaintCard(string title, string note, Paint? paint, Func<WelderSettings, Paint?, WelderSettings> change)
    {
        var parts = Ui.Across(10, Ui.Swatch(paint), Ui.Button("Use my paint colour", () => _click(now => (now.On, now.PlayerPaint is { } mine ? change(now.Settings, mine) : now.Settings))));
        if (paint != null)
            parts.Children.Add(Ui.Button("Clear", () => Set(x => change(x, null))));
        return Ui.CardOf(null, Ui.Between(Ui.Column(2, Ui.Text(title, 19, Ui.Ink, true), Ui.Text(paint == null ? note + " None is set." : note, 16, Ui.Quiet)), parts));
    }
}
