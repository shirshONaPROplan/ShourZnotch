using System.Windows;
using System.Windows.Media;

namespace ShourZnotch.Core;

/// A tick in a ring that draws itself: the ring closes, then the tick is written inside it.
static class TickArt
{
    /// A mark or a side note with this glyph is drawn by this class.
    public const string Glyph = "\uE73E";
    public const double Seconds = 0.55;

    public static void Draw(DrawingContext dc, Point centre, double radius, double progress, Brush brush)
    {
        progress = Math.Clamp(progress, 0, 1);
        if (progress <= 0) return;
        var pen = new Pen(brush, 1.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };

        double ring = Math.Min(1, progress / 0.6);
        if (ring >= 1) dc.DrawEllipse(null, pen, centre, radius, radius);
        else
        {
            double angle = ring * 2 * Math.PI;
            var arc = new StreamGeometry();
            using (var x = arc.Open())
            {
                x.BeginFigure(new Point(centre.X, centre.Y - radius), false, false);
                x.ArcTo(new Point(centre.X + radius * Math.Sin(angle), centre.Y - radius * Math.Cos(angle)),
                    new Size(radius, radius), 0, angle > Math.PI, SweepDirection.Clockwise, true, false);
            }
            dc.DrawGeometry(null, pen, arc);
        }

        double written = Math.Clamp((progress - 0.5) / 0.5, 0, 1);
        if (written <= 0) return;
        Point At(double x, double y) => new(centre.X + x * radius, centre.Y + y * radius);
        Point a = At(-0.46, 0.02), b = At(-0.13, 0.36), c = At(0.46, -0.30);
        double first = (b - a).Length, second = (c - b).Length, done = written * (first + second);
        dc.DrawLine(pen, a, done >= first ? b : a + (b - a) * (done / first));
        if (done > first) dc.DrawLine(pen, b, b + (c - b) * ((done - first) / second));
    }
}

/// The tick as a mark beside the time.
sealed class TickSign : FrameworkElement
{
    double _progress;
    Brush _brush = Theme.Primary;

    public double Progress
    {
        get => _progress;
        set { if (value != _progress) { _progress = value; InvalidateVisual(); } }
    }
    public Brush Brush
    {
        set { _brush = value; InvalidateVisual(); }
    }

    protected override void OnRender(DrawingContext dc) => TickArt.Draw(dc, new Point(Width / 2, Height / 2), 6.5, _progress, _brush);
}
