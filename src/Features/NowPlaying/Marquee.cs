using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ShourZnotch.Core;

namespace ShourZnotch.Features.NowPlaying;

/// One line that scrolls round when it is too long: waits 2 s, moves at 30 DIP per second, waits again.
sealed class Marquee : Grid
{
    const double Gap = 40, Speed = 30, Fade = 12;

    readonly TranslateTransform _move = new();
    readonly DispatcherTimer _wait = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(2) };
    readonly Func<double, bool> _tick;
    readonly Brush? _restMask, _movingMask;
    readonly double _distance;
    bool _scrolling;

    public Marquee(string text, double width, double size, FontWeight weight, Brush brush)
    {
        Width = width;
        HorizontalAlignment = HorizontalAlignment.Left;
        var first = Line(text, size, weight, brush);
        first.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double length = first.DesiredSize.Width;
        Height = Math.Ceiling(first.DesiredSize.Height);
        _tick = Tick;

        var strip = new Canvas { Width = width, Height = Height, RenderTransform = _move };
        strip.Children.Add(first);
        Children.Add(strip);
        if (length <= width + 0.5) return;

        _distance = length + Gap;
        var second = Line(text, size, weight, brush);
        Canvas.SetLeft(second, _distance);
        strip.Children.Add(second);
        Clip = new RectangleGeometry(new Rect(0, 0, width, Height));
        _restMask = Mask(width, false);
        _movingMask = Mask(width, true);
        OpacityMask = _restMask;

        _wait.Tick += (_, _) => { _wait.Stop(); if (Calm.On) return; _scrolling = true; OpacityMask = _movingMask; FrameClock.Run(_tick); };
        Loaded += (_, _) => { if (!_scrolling) _wait.Start(); };
        Unloaded += (_, _) => { if (!IsLoaded) Rest(); };
    }

    static TextBlock Line(string text, double size, FontWeight weight, Brush brush)
    {
        var t = Theme.Text(text, size, weight, brush);
        t.TextTrimming = TextTrimming.None;
        return t;
    }

    static Brush Mask(double width, bool fadeLeft)
    {
        var mask = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(0, 0), EndPoint = new Point(width, 0) };
        mask.GradientStops.Add(new GradientStop(fadeLeft ? Colors.Transparent : Colors.Black, 0));
        mask.GradientStops.Add(new GradientStop(Colors.Black, Fade / width));
        mask.GradientStops.Add(new GradientStop(Colors.Black, 1 - Fade / width));
        mask.GradientStops.Add(new GradientStop(Colors.Transparent, 1));
        mask.Freeze();
        return mask;
    }

    void Rest()
    {
        _wait.Stop();
        _scrolling = false;
        _move.X = 0;
        OpacityMask = _restMask;
    }

    bool Tick(double dt)
    {
        if (!_scrolling) return false;
        _move.X -= Speed * dt;
        if (_move.X > -_distance) return true;
        Rest();
        if (IsLoaded) _wait.Start();
        return false;
    }
}

/// Text that changes in place: the old one leaves upwards while the new one arrives from below, 180 ms.
sealed class TextSwap : Grid
{
    readonly Func<string, FrameworkElement> _make;
    readonly Motion _motion;
    FrameworkElement? _old, _current;
    string _text;

    public TextSwap(string text, Func<string, FrameworkElement> make)
    {
        _make = make;
        _text = text;
        _motion = new Motion(this, Step);
        _current = New(text);
        Children.Add(_current);
    }

    FrameworkElement New(string text)
    {
        var element = _make(text);
        element.VerticalAlignment = VerticalAlignment.Top;
        element.HorizontalAlignment = HorizontalAlignment.Left;
        element.RenderTransform = new TranslateTransform();
        return element;
    }

    public void Set(string text)
    {
        if (text == _text) return;
        _text = text;
        if (_old != null) Children.Remove(_old);
        _old = _current;
        _current = New(text);
        Children.Add(_current);
        _motion.Start(0.18);
    }

    void Step(double t)
    {
        double p = Motion.EaseOut(t);
        if (_old != null)
        {
            _old.Opacity = 1 - p;
            ((TranslateTransform)_old.RenderTransform).Y = Calm.On ? 0 : -6 * p;
        }
        if (_current != null)
        {
            _current.Opacity = p;
            ((TranslateTransform)_current.RenderTransform).Y = Calm.On ? 0 : 6 * (1 - p);
        }
        if (t >= 1 && _old != null)
        {
            Children.Remove(_old);
            _old = null;
        }
    }
}
