using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using SE2Core;

namespace SE2BuildAndRepair;

/// <summary>
/// Building blocks of the settings window. Made by hand, because the game's own styles draw on a transparent
/// background and resize themed controls. UI thread only: every brush is created when it is used.
/// </summary>
internal static class Ui
{
    public static readonly Color Back = Color.FromRgb(20, 23, 28), Rail = Color.FromRgb(14, 16, 20), Card = Color.FromRgb(31, 35, 42),
        Line = Color.FromRgb(55, 61, 71), Raised = Color.FromRgb(50, 57, 68), Ink = Color.FromRgb(236, 239, 243), Quiet = Color.FromRgb(160, 170, 182),
        Accent = Color.FromRgb(62, 207, 142), OnAccent = Color.FromRgb(8, 30, 20), Warn = Color.FromRgb(255, 193, 94), Danger = Color.FromRgb(255, 122, 106);

    public static IBrush Brush(Color colour) => new SolidColorBrush(colour);

    public static TextBlock Text(string text, double size = 17, Color? colour = null, bool bold = false) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = bold ? FontWeight.Bold : FontWeight.Normal,
        Foreground = Brush(colour ?? Ink),
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center,
    };

    public static StackPanel Column(double spacing, params Control[] children)
    {
        var panel = new StackPanel { Spacing = spacing };
        panel.Children.AddRange(children);
        return panel;
    }

    public static StackPanel Across(double spacing, params Control[] children)
    {
        var panel = Column(spacing, children);
        panel.Orientation = Orientation.Horizontal;
        return panel;
    }

    /// <summary>Left takes the space that right leaves.</summary>
    public static Control Between(Control left, Control right)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        left.VerticalAlignment = right.VerticalAlignment = VerticalAlignment.Center;
        right.Margin = new Thickness(16, 0, 0, 0);
        Grid.SetColumn(right, 1);
        row.Children.Add(left);
        row.Children.Add(right);
        return row;
    }

    /// <summary>Equal columns.</summary>
    public static Control Columns(double gap, params Control[] children)
    {
        var grid = new Grid { Margin = new Thickness(-gap / 2, 0) };
        for (int i = 0; i < children.Length; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            children[i].Margin = new Thickness(gap / 2, 0);
            Grid.SetColumn(children[i], i);
            grid.Children.Add(children[i]);
        }
        return grid;
    }

    public static Border CardOf(string? title, params Control[] children)
    {
        var content = Column(14);
        if (title != null)
            content.Children.Add(Text(title, 19, Ink, true));
        content.Children.AddRange(children);
        return new Border { Background = Brush(Card), Padding = new Thickness(20, 16), Child = content };
    }

    public static Border Button(string label, Action click, Color? fill = null, Color? ink = null, double size = 17)
    {
        var text = Text(label, size, ink ?? Ink, true);
        text.HorizontalAlignment = HorizontalAlignment.Center;
        text.TextWrapping = TextWrapping.NoWrap;
        return Clickable(new Border { Background = Brush(fill ?? Raised), Padding = new Thickness(16, 8), Child = text, HorizontalAlignment = HorizontalAlignment.Left }, click);
    }

    public static Border Clickable(Border border, Action click)
    {
        border.PointerEntered += (_, _) => border.Opacity = 0.8;
        border.PointerExited += (_, _) => border.Opacity = 1;
        border.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            if (e.GetCurrentPoint(border).Properties.IsLeftButtonPressed)
                Safely(click);
        };
        return border;
    }

    /// <summary>An error in an input handler would close the game.</summary>
    private static void Safely(Action action)
    {
        try { action(); }
        catch (Exception ex) { Log.Write($"Settings window error: {ex}"); }
    }

    /// <summary>A row with a switch. The whole row can be clicked.</summary>
    public static Control Switch(string label, string? note, bool on, Action click)
    {
        var left = Column(2, Text(label));
        if (note != null)
            left.Children.Add(Text(note, 15, Quiet));
        var knob = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(11),
            Background = Brush(on ? OnAccent : Quiet),
            HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Margin = new Thickness(4, 0),
        };
        var track = new Border { Width = 56, Height = 30, CornerRadius = new CornerRadius(15), Background = Brush(on ? Accent : Raised), Child = knob };
        var state = Text(on ? "On" : "Off", 16, on ? Accent : Quiet, on);
        return Clickable(new Border { Background = Brushes.Transparent, Child = Between(left, Across(12, state, track)) }, click);
    }

    /// <summary>All options side by side, the current one lit.</summary>
    public static Control Choice(string? label, IReadOnlyList<string> options, int current, Action<int> click)
    {
        var parts = new Control[options.Count];
        for (int i = 0; i < options.Count; i++)
        {
            int index = i;
            var text = Text(options[i], 16, i == current ? OnAccent : Ink, i == current);
            text.TextAlignment = TextAlignment.Center;
            parts[i] = Clickable(new Border { Background = Brush(i == current ? Accent : Raised), Padding = new Thickness(6, 10), Child = text }, () => click(index));
        }
        var row = Columns(4, parts);
        return label == null ? row : Column(8, Text(label, 16, Quiet), row);
    }

    /// <summary>A bar to drag, with buttons for small steps. A drag is only sent when the bar is let go.</summary>
    public static Control Slider(string label, int value, int min, int max, int step, Action<bool> dragging, Action<int> set)
    {
        const double width = 200, handleWidth = 12;
        var number = Text($"{value} m", 17, Ink, true);
        number.Width = 70;
        number.TextAlignment = TextAlignment.Right;
        var fill = new Border { Height = 8, Background = Brush(Accent), HorizontalAlignment = HorizontalAlignment.Left };
        var handle = new Border { Width = handleWidth, Height = 24, Background = Brush(Ink), HorizontalAlignment = HorizontalAlignment.Left };
        var bar = new Panel { Width = width, Height = 34, Background = Brushes.Transparent };
        bar.Children.AddRange([new Border { Height = 8, Background = Brush(Raised) }, fill, handle]);
        int shown = value;
        bool held = false;
        Draw();

        bar.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            if (!e.GetCurrentPoint(bar).Properties.IsLeftButtonPressed)
                return;
            e.Pointer.Capture(bar);
            dragging(held = true);
            Follow(e);
        };
        bar.PointerMoved += (_, e) =>
        {
            if (held)
                Follow(e);
        };
        bar.PointerReleased += (_, e) =>
        {
            Safely(Finish);
            e.Pointer.Capture(null);
        };
        bar.PointerCaptureLost += (_, _) => Safely(Finish);

        return Between(Text(label), Across(8, number, Step("−", -step), bar, Step("+", step)));

        Control Step(string sign, int by)
        {
            var button = Button(sign, () => set(by));
            button.Padding = new Thickness(0, 6);
            button.Width = 40;
            return button;
        }

        void Follow(PointerEventArgs e)
        {
            double part = Math.Clamp((e.GetPosition(bar).X - handleWidth / 2) / (width - handleWidth), 0, 1);
            shown = Math.Clamp((int)Math.Round((min + part * (max - min)) / step) * step, min, max);
            number.Text = $"{shown} m";
            Draw();
        }

        void Finish()
        {
            if (!held)
                return;
            held = false;
            if (shown != value)
                set(shown - value);
            dragging(false);
        }

        void Draw()
        {
            double at = Place(shown), zero = Place(Math.Max(0, min));
            handle.Margin = new Thickness(at, 0, 0, 0);
            fill.Margin = new Thickness(Math.Min(at, zero) + handleWidth / 2, 0, 0, 0);
            fill.Width = Math.Abs(at - zero);
        }

        double Place(int metres) => (metres - min) / (double)(max - min) * (width - handleWidth);
    }

    public static Control Swatch(Paint? paint)
    {
        var swatch = new Border { Width = 74, Height = 38, BorderThickness = new Thickness(2), BorderBrush = Brush(Line), Background = Brush(Back) };
        if (paint is { } p)
            swatch.Background = Brush(new HsvColor(1, p.H * 360.0 / 255, p.S / 255.0, p.V / 255.0).ToRgb());
        return swatch;
    }
}
