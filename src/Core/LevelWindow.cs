using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace ShourZnotch.Core;

/// The volume (and brightness) level, on its own just above the taskbar, in the middle. It takes no clicks and no
/// keyboard, and is gone when there is nothing to say.
sealed class LevelWindow : Window
{
    const double BarWidth = LevelBar.Wide, BarHeight = LevelBar.High, Margins = 22, AboveTaskbar = 14;

    readonly LevelBar _bar = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly TranslateTransform _rise = new();
    readonly DispatcherTimer _frame = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    readonly Stopwatch _clock = new();
    bool _showing;

    /// The size set for the island, and "Reduce motion".
    public double Zoom = 1;
    public bool Still;

    public LevelWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Width = BarWidth + 2 * Margins;
        Height = BarHeight + 2 * Margins;
        Opacity = 0;
        _bar.RenderTransform = _rise;
        Content = new Grid { Children = { _bar } };
        _frame.Tick += (_, _) =>
        {
            bool more = _bar.Step(_clock.Elapsed.TotalSeconds);
            _clock.Restart();
            if (!more) _frame.Stop();
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        var style = Native.GetWindowLongPtr(handle, Native.GWL_EXSTYLE);
        Native.SetWindowLongPtr(handle, Native.GWL_EXSTYLE,
            (nint)(style | Native.WS_EX_TRANSPARENT | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW));
    }

    /// Bottom middle of the screen the pointer is on, ending where the taskbar begins. In pixels, so that screens
    /// scaled differently come out right.
    void Place()
    {
        var handle = new WindowInteropHelper(this).EnsureHandle();
        var area = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int x = area.Left + (int)((area.Width - Width * dpi) / 2);
        int y = area.Bottom - (int)((Height - (Margins - AboveTaskbar) * Zoom) * dpi);
        Native.SetWindowPos(handle, 0, x, y, 0, 0, 0x0001 | 0x0004 | 0x0010);        // size, order and focus stay
    }

    /// null: fade away.
    public void Level(SideNote? note)
    {
        if (note == null)
        {
            if (!_showing) return;
            _showing = false;
            var out_ = new DoubleAnimation(0, TimeSpan.FromMilliseconds(220));
            out_.Completed += (_, _) => { if (!_showing) Hide(); };
            BeginAnimation(OpacityProperty, out_);
            return;
        }
        _bar.Show(note, snap: !_showing || Still);
        if (!_showing && !Still)          // it comes up a little as it appears
            _rise.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(12, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = new CubicEase() });
        ((FrameworkElement)Content).LayoutTransform = new ScaleTransform(Zoom, Zoom);
        Width = (BarWidth + 2 * Margins) * Zoom;
        Height = (BarHeight + 2 * Margins) * Zoom;
        Place();
        if (!_showing) { Show(); Place(); BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(120))); }
        _showing = true;
        _clock.Restart();
        _frame.Start();
    }
}

/// The level as a black card: the speaker or sun, then sixteen small blocks that fill in turn, gliding rather than
/// stepping.
sealed class LevelBar : FrameworkElement
{
    public const double Wide = 252, High = 46;
    const int Blocks = 16;
    const double From = 48, Block = 10, Gap = 2, Tall = 9;
    static readonly Brush Card = Theme.Freeze(Color.FromArgb(0xF2, 0x0C, 0x0C, 0x0E)), Ink = Theme.Freeze(Color.FromRgb(0xF2, 0xF2, 0xF5));
    static readonly Brush Empty = Theme.Freeze(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
    static readonly Pen Edge = Frozen(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)), Rim = Frozen(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));

    string _glyph = "";
    double _to;
    /// Where the fill stands on its way to the level.
    internal double At { get; private set; }

    public LevelBar() { Width = Wide; Height = High; }

    static Pen Frozen(Color colour)
    {
        var pen = new Pen(Theme.Freeze(colour), 1);
        pen.Freeze();
        return pen;
    }

    public void Show(SideNote note, bool snap)
    {
        _glyph = note.Glyph;
        _to = note.Muted || !double.IsFinite(note.Level) ? 0 : Math.Clamp(note.Level, 0, 1);
        if (snap) At = _to;
        InvalidateVisual();
    }

    /// Eases towards the level: fast at first, settling softly. True while still on its way.
    public bool Step(double seconds)
    {
        if (At == _to) return false;
        At += (_to - At) * (1 - Math.Exp(-Math.Clamp(seconds, 0, 0.1) * 16));
        if (Math.Abs(_to - At) < 0.001) At = _to;
        InvalidateVisual();
        return true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRoundedRectangle(Card, Rim, new Rect(0.5, 0.5, Wide - 1, High - 1), 14, 14);
        var icon = new FormattedText(_glyph, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(Theme.Icons, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 22, Ink, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(icon, new Point(15, (High - icon.Height) / 2));
        double top = Math.Round((High - Tall) / 2);
        for (int i = 0; i < Blocks; i++)
        {
            var box = new Rect(From + i * (Block + Gap) + 0.5, top + 0.5, Block, Tall);
            dc.DrawRoundedRectangle(Empty, Edge, box, 1.5, 1.5);
            double full = Math.Clamp(At * Blocks - i, 0, 1);          // the last one fills from the left
            if (full > 0) dc.DrawRoundedRectangle(Ink, null, new Rect(box.X - 0.5, box.Y - 0.5, (Block + 1) * full, Tall + 1), 1.5, 1.5);
        }
    }
}
