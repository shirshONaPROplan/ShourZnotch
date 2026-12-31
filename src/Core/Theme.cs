using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace ShourZnotch.Core;

/// Colours, type and small controls. Everything here is frozen or stateless; use these instead of new brushes.
public static class Theme
{
    public static readonly Color IslandBlack = Color.FromRgb(0, 0, 0);
    public static readonly Color Green = Color.FromRgb(0x30, 0xD1, 0x58);
    public static readonly Color SpotifyGreen = Color.FromRgb(0x1E, 0xD7, 0x60);
    public static readonly Color Red = Color.FromRgb(0xFF, 0x45, 0x3A);
    public static readonly Color Orange = Color.FromRgb(0xFF, 0x9F, 0x0A);
    public static readonly Color Yellow = Color.FromRgb(0xFF, 0xD6, 0x0A);
    public static readonly Color Gold = Color.FromRgb(0xFF, 0xB3, 0x00);
    public static readonly Color Blue = Color.FromRgb(0x0A, 0x84, 0xFF);
    public static readonly Color Purple = Color.FromRgb(0xBF, 0x5A, 0xF2);
    public static readonly Color Teal = Color.FromRgb(0x64, 0xD2, 0xFF);
    public static readonly Color Terracotta = Color.FromRgb(0xD9, 0x77, 0x57);

    public static readonly Brush Black = Freeze(IslandBlack);
    public static readonly Brush Primary = Freeze(Colors.White);
    public static readonly Brush Secondary = Freeze(Color.FromArgb(0x99, 0xEB, 0xEB, 0xF5));
    public static readonly Brush Tertiary = Freeze(Color.FromArgb(0x5C, 0xEB, 0xEB, 0xF5));
    public static readonly Brush Fill = Freeze(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));
    public static readonly Brush FillHover = Freeze(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));
    public static readonly Brush Hairline = Freeze(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));

    public static readonly FontFamily Display = new("Segoe UI Variable Display");
    public static readonly FontFamily Body = new("Segoe UI Variable Text");
    public static readonly FontFamily Small = new("Segoe UI Variable Small");
    public static readonly FontFamily Icons = new("Segoe Fluent Icons");

    public static SolidColorBrush Freeze(Color color) { var b = new SolidColorBrush(color); b.Freeze(); return b; }

    /// Picks Small (<12), Body (12-19) or Display (>=20); one line, ellipsis.
    public static TextBlock Text(string text, double size, FontWeight weight, Brush? brush = null)
    {
        var t = new TextBlock
        {
            Text = text, FontSize = size, FontWeight = weight, Foreground = brush ?? Primary,
            FontFamily = size < 12 ? Small : size < 20 ? Body : Display,
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
        };
        return t;
    }

    /// Same as Text with tabular digits, for times and percentages.
    public static TextBlock Number(string text, double size, FontWeight weight, Brush? brush = null)
    {
        var t = Text(text, size, weight, brush);
        System.Windows.Documents.Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
        return t;
    }

    public static TextBlock Icon(string glyph, double size, Brush? brush = null) => new()
    {
        Text = glyph, FontFamily = Icons, FontSize = size, Foreground = brush ?? Primary,
        VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
    };

    /// Borderless button. hit = square hit area; it dips while pressed; circle FillHover on hover.
    public static Button IconButton(string glyph, double size, double hit, string tooltip, Action click, bool dips = true)
        => Button(Icon(glyph, size), hit, hit, hit / 2, false, tooltip, click, dips);

    /// Rounded text button (height 32, radius 16, Fill background).
    public static Button TextButton(string text, Action click, Brush? foreground = null)
        => Button(new Border { Padding = new Thickness(14, 0, 14, 0), Child = Text(text, 13, FontWeights.SemiBold, foreground) }, double.NaN, 32, 16, true, text, click);

    /// A button template whose face can shrink while what takes the click stays full size.
    public static FrameworkElementFactory Hit(FrameworkElementFactory face)
    {
        var hit = new FrameworkElementFactory(typeof(Border));
        hit.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        hit.AppendChild(face);
        return hit;
    }

    static Button Button(FrameworkElement content, double w, double h, double radius, bool filled, string tooltip, Action click, bool dips = true)
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.Name = "bg";
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
        border.SetValue(Border.BackgroundProperty, filled ? Fill : Brushes.Transparent);
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1.5));
        border.SetValue(Border.BorderBrushProperty, Brushes.Transparent);
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(cp);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = Hit(border) };
        var over = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        over.Setters.Add(new Setter(Border.BackgroundProperty, FillHover, "bg"));
        template.Triggers.Add(over);
        var down = new Trigger { Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, Value = true };
        down.Setters.Add(new Setter(UIElement.OpacityProperty, 0.6, "bg"));
        template.Triggers.Add(down);
        var keyed = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        keyed.Setters.Add(new Setter(Border.BorderBrushProperty, Primary, "bg"));
        template.Triggers.Add(keyed);
        var b = new Button { Content = content, Width = w, Height = h, Template = template, Focusable = true, FocusVisualStyle = null, Cursor = Cursors.Hand, ToolTip = tooltip };
        System.Windows.Automation.AutomationProperties.SetName(b, tooltip);
        b.Click += (_, e) => { e.Handled = true; click(); };
        if (dips) Dip.On(b);
        return b;
    }

    /// Circular progress ring (0..1), used for timers, quota-style readings and the jury countdown.
    public static Path Ring(double diameter, double thickness, double progress, Brush brush)
    {
        var p = new Path { Width = diameter, Height = diameter, Stroke = brush, StrokeThickness = thickness, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        SetRing(p, diameter, thickness, progress);
        return p;
    }

    public static void SetRing(Path ring, double diameter, double thickness, double progress)
    {
        double r = (diameter - thickness) / 2, c = diameter / 2, a = Math.Clamp(progress, 0.0001, 0.9999) * 2 * Math.PI;
        var g = new StreamGeometry();
        using (var x = g.Open())
        {
            x.BeginFigure(new Point(c, c - r), false, false);
            x.ArcTo(new Point(c + r * Math.Sin(a), c - r * Math.Cos(a)), new Size(r, r), 0, a > Math.PI, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        ring.Data = g;
    }
}

/// A button dips while it is pressed: about 3 DIP narrower, so a small round one shows it well and a long row barely.
/// Under the pointer it rises a little, about 2 DIP.
static class Dip
{
    public static double Scale(double width) => 1 - Math.Clamp(3 / Math.Max(1, width), 0.015, 0.08);
    public static double Lift(double width) => 1 + Math.Min(2 / Math.Max(1, width), 0.05);

    public static void On(Button button)
    {
        var spring = new Spring(1, Springs.Swell);
        ScaleTransform? scale = null;
        bool down = false, over = false;
        Func<double, bool> tick = dt =>
        {
            bool more = spring.Step(dt, 0.001);
            if (scale != null) scale.ScaleX = scale.ScaleY = spring.Value;
            return more;
        };
        void Aim()
        {
            if (scale == null)
            {
                if (!(down || over) || FrameClock.Reduced || button.Template?.FindName("bg", button) is not FrameworkElement face) return;
                face.RenderTransformOrigin = new Point(0.5, 0.5);
                face.RenderTransform = scale = new ScaleTransform(1, 1);
            }
            spring.Target = FrameClock.Reduced ? 1 : down ? Scale(button.ActualWidth) : over ? Lift(button.ActualWidth) : 1;
            FrameClock.Run(tick);
        }
        button.MouseEnter += (_, _) => { over = true; Aim(); };
        button.MouseLeave += (_, _) => { over = false; Aim(); };
        button.PreviewMouseLeftButtonDown += (_, _) => { down = true; Aim(); };
        button.PreviewMouseLeftButtonUp += (_, _) => { down = false; Aim(); };
        button.LostMouseCapture += (_, _) => { down = false; Aim(); };
    }
}

/// The pieces of a card arrive one after another: each rises a few DIP and fades in.
static class Arrive
{
    public const double Rise = 12, Gap = 0.045, Each = 0.26;
    const int Most = 8;                     // later rows are further down than anyone is looking
    // how solid a piece is when nothing is moving it: read once, so that a second run does not take a half-faded one
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, System.Runtime.CompilerServices.StrongBox<double>> Solid = new();

    public static void On(FrameworkElement owner, Func<IEnumerable<FrameworkElement>> pieces) =>
        owner.Loaded += (_, _) => Run(pieces().Take(Most).ToList());

    internal static void Run(IReadOnlyList<FrameworkElement> pieces)
    {
        if (FrameClock.Reduced || Decor.Still || pieces.Count == 0) return;
        var moving = pieces.Select(p => (Piece: p, Move: new TranslateTransform(0, Rise), Opacity: Solid.GetValue(p, e => new(e.Opacity)).Value)).ToList();
        foreach (var m in moving) { m.Piece.RenderTransform = m.Move; m.Piece.Opacity = 0; }
        double time = 0;
        FrameClock.Run(dt =>
        {
            time += dt;
            for (int i = 0; i < moving.Count; i++)
            {
                double left = 1 - Math.Clamp((time - i * Gap) / Each, 0, 1), done = 1 - left * left * left;
                moving[i].Move.Y = (1 - done) * Rise;
                moving[i].Piece.Opacity = moving[i].Opacity * done;
            }
            if (time < Each + (moving.Count - 1) * Gap) return true;
            foreach (var m in moving) Solid.Remove(m.Piece);
            return false;
        });
    }
}

/// Settings rows, so every feature's settings look alike.
public static class SettingsUi
{
    public static FrameworkElement Section(string title, params UIElement[] rows)
    {
        var p = new StackPanel { Margin = new Thickness(0, 0, 0, 20) };
        p.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
        foreach (var r in rows) p.Children.Add(r);
        return p;
    }

    public static FrameworkElement Row(string label, FrameworkElement control, string? help = null)
    {
        var d = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
        DockPanel.SetDock(control, Dock.Right);
        control.VerticalAlignment = VerticalAlignment.Center;
        d.Children.Add(control);
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        left.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
        if (help != null) left.Children.Add(new TextBlock { Text = help, TextWrapping = TextWrapping.Wrap, Opacity = 0.65, FontSize = 12 });
        d.Children.Add(left);
        return d;
    }

    public static FrameworkElement Toggle(string label, bool value, Action<bool> changed, string? help = null)
    {
        var c = new CheckBox { IsChecked = value };
        System.Windows.Automation.AutomationProperties.SetName(c, label);
        c.Checked += (_, _) => changed(true); c.Unchecked += (_, _) => changed(false);
        return Row(label, c, help);
    }

    public static FrameworkElement Choice(string label, IReadOnlyList<string> options, int selected, Action<int> changed, string? help = null)
    {
        var c = new ComboBox { ItemsSource = options, SelectedIndex = selected, MinWidth = 180 };
        c.SelectionChanged += (_, _) => changed(c.SelectedIndex);
        return Row(label, c, help);
    }

    public static FrameworkElement Slider(string label, double min, double max, double step, double value, Func<double, string> format, Action<double> changed, string? help = null)
    {
        var s = new Slider { Minimum = min, Maximum = max, Value = value, TickFrequency = step, IsSnapToTickEnabled = true, Width = 180 };
        var t = new TextBlock { Width = 56, TextAlignment = TextAlignment.Right, Text = format(value), VerticalAlignment = VerticalAlignment.Center };
        s.ValueChanged += (_, e) => { t.Text = format(e.NewValue); changed(e.NewValue); };
        var p = new StackPanel { Orientation = Orientation.Horizontal }; p.Children.Add(s); p.Children.Add(t);
        return Row(label, p, help);
    }

    public static FrameworkElement TextField(string label, string value, Action<string> changed, string? help = null)
    {
        var b = new TextBox { Text = value, Width = 220 };
        b.LostFocus += (_, _) => changed(b.Text);
        return Row(label, b, help);
    }
}