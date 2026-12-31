using System.Windows;
using System.Windows.Media;

namespace ShourZnotch.Core;

/// The glow under the pointer when the island is pressed: it starts at that point, spreads past the body
/// and is gone. One circle drawn once; only its size, place and strength change. Coordinates: the body's.
sealed class PressLight : FrameworkElement
{
    internal const double Seconds = 0.45, Strongest = 0.20;
    const double Start = 12;
    static readonly Brush Glow = MakeGlow();

    readonly ScaleTransform _size = new(Start, Start);
    readonly TranslateTransform _at = new();
    double _t = Seconds;

    public PressLight()
    {
        IsHitTestVisible = false;
        Visibility = Visibility.Collapsed;
        Opacity = 0;
        RenderTransform = new TransformGroup { Children = { _size, _at } };
    }

    internal Point At => new(_at.X, _at.Y);
    internal double Radius => _size.ScaleX;

    /// A press while the last one is still glowing starts again from here.
    public void Press(Point at)
    {
        _t = 0;
        _at.X = at.X; _at.Y = at.Y;
        _size.ScaleX = _size.ScaleY = Start;
        Opacity = Strongest;
        Visibility = Visibility.Visible;
    }

    public void Stop()
    {
        _t = Seconds;
        Opacity = 0;
        Visibility = Visibility.Collapsed;
    }

    /// width and height: the body as it is now, which may be growing under the glow. False once it is out.
    public bool Step(double dt, double width, double height)
    {
        if (_t >= Seconds) return false;
        _t += dt;
        if (_t >= Seconds) { Stop(); return false; }
        double p = _t / Seconds, q = 1 - p;
        // to the farthest corner and well beyond, because the edge of the gradient is clear
        double x = Math.Abs(_at.X) + width / 2, y = Math.Max(Math.Abs(_at.Y), Math.Abs(height - _at.Y));
        double reach = 1.5 * Math.Sqrt(x * x + y * y);
        _size.ScaleX = _size.ScaleY = Start + (reach - Start) * (1 - q * q * q);
        Opacity = Strongest * q;
        return true;
    }

    protected override void OnRender(DrawingContext dc) => dc.DrawEllipse(Glow, null, default, 1, 1);

    static Brush MakeGlow()
    {
        var brush = new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop(Colors.White, 0),
                new GradientStop(Color.FromArgb(0xA0, 255, 255, 255), 0.55),
                new GradientStop(Color.FromArgb(0, 255, 255, 255), 1),
            },
        };
        brush.Freeze();
        return brush;
    }
}
