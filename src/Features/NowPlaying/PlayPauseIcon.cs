using System.Windows;
using System.Windows.Media;
using ShourZnotch.Core;

namespace ShourZnotch.Features.NowPlaying;

/// Two quads that morph between pause (t = 0, shown while playing) and play (t = 1), in a 20 x 28 box.
sealed class PlayPauseIcon : LiveDrawing
{
    static readonly Point[] PauseShape =
        { new(0, 0), new(7, 0), new(7, 28), new(0, 28), new(13, 0), new(20, 0), new(20, 28), new(13, 28) };
    static readonly Point[] PlayShape =
        { new(0, 0), new(11, 7), new(11, 21), new(0, 28), new(11, 7), new(22, 14), new(22, 14), new(11, 21) };
    static readonly Pen Edge = MakePen();

    readonly NowPlayingModel _model;
    readonly StreamGeometry _shape = new();
    readonly Func<double, bool> _tick;
    Spring _t;

    public PlayPauseIcon(NowPlayingModel model)
    {
        _model = model;
        Width = 20; Height = 28;
        _t = new Spring(model.Playing ? 0 : 1, Springs.Icon);
        _tick = dt =>
        {
            bool more = _t.Step(dt, 0.001);
            Redraw();
            return more;
        };
        Redraw();
        model.Changed += OnChanged;
    }

    static Pen MakePen()
    {
        var pen = new Pen(Theme.Primary, 1.5) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        return pen;
    }

    void OnChanged()
    {
        double target = _model.Playing ? 0 : 1;
        if (_t.Target == target) return;
        _t.Target = target;
        if (IsLoaded && !Calm.On) FrameClock.Run(_tick);
        else
        {
            _t.Snap(target);
            Redraw();
        }
    }

    protected override void Draw(DrawingContext dc)
    {
        double t = _t.Value;
        Point At(int i) => new(
            PauseShape[i].X + (PlayShape[i].X - PauseShape[i].X) * t,
            PauseShape[i].Y + (PlayShape[i].Y - PauseShape[i].Y) * t);
        using (var g = _shape.Open())
        {
            for (int quad = 0; quad < 8; quad += 4)
            {
                g.BeginFigure(At(quad), true, true);
                for (int i = 1; i < 4; i++) g.LineTo(At(quad + i), true, false);
            }
        }
        dc.DrawGeometry(Theme.Primary, Edge, _shape);
    }
}
