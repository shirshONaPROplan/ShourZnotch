using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using ShourZnotch.Core;

namespace ShourZnotch.Features.NowPlaying;

/// A ring round the small album art that fills, from the top clockwise, as the song plays. Nothing without a length.
sealed class SongRing : FrameworkElement
{
    static readonly Brush Track = Theme.Freeze(Color.FromArgb(0x3C, 0xFF, 0xFF, 0xFF));
    readonly NowPlayingModel _model;
    readonly double _thickness;
    // once a second is as often as a ring this small can show a difference
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    public SongRing(NowPlayingModel model, double size, double thickness)
    {
        _model = model;
        _thickness = thickness;
        Width = Height = size;
        IsHitTestVisible = false;
        _timer.Tick += (_, _) => InvalidateVisual();
        Decor.Animate(this, _timer, inLightMode: true);
        Loaded += (_, _) => InvalidateVisual();
        model.Changed += InvalidateVisual;
    }

    /// How much of the song has played, 0..1; negative when that is not known.
    internal double Done => _model.Duration > TimeSpan.Zero
        ? Math.Clamp(_model.Position / _model.Duration, 0, 1) : -1;

    protected override void OnRender(DrawingContext dc)
    {
        double done = Done;
        if (done < 0) return;
        double c = Width / 2, r = c - _thickness / 2;
        dc.DrawEllipse(null, new Pen(Track, _thickness), new Point(c, c), r, r);
        if (done <= 0.001) return;
        double a = Math.Min(done, 0.9999) * 2 * Math.PI;
        var arc = new StreamGeometry();
        using (var x = arc.Open())
        {
            x.BeginFigure(new Point(c, c - r), false, false);
            x.ArcTo(new Point(c + r * Math.Sin(a), c - r * Math.Cos(a)), new Size(r, r), 0, a > Math.PI, SweepDirection.Clockwise, true, false);
        }
        arc.Freeze();
        var pen = new Pen(new SolidColorBrush(_model.BarColour), _thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawGeometry(null, pen, arc);
    }
}
