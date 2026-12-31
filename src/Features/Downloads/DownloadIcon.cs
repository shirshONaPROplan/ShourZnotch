using System.Windows;
using System.Windows.Media;
using ShourZnotch.Core;

namespace ShourZnotch.Features.Downloads;

/// The white down arrow on a bar, drawn in a 108 x 144 box and scaled to about 18 DIP high, with a dot for
/// files not yet looked at.
sealed class DownloadIcon : FrameworkElement
{
    static readonly Geometry Arrow = Freeze("M54,0 L54,114 M0,56 L54,112 L108,56");
    static readonly Rect Bar = new(0, 130, 108, 14);
    static readonly Pen Stroke = MakePen();
    static readonly Brush Dot = Theme.Freeze(Theme.Blue);

    readonly double _scale;
    bool _unseen;

    public DownloadIcon(double height = 18)
    {
        _scale = height / 144;
        Width = 108 * _scale;
        Height = height;
        VerticalAlignment = VerticalAlignment.Center;
        HorizontalAlignment = HorizontalAlignment.Center;
    }

    public bool Unseen
    {
        set
        {
            if (_unseen == value) return;
            _unseen = value;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.PushTransform(new ScaleTransform(_scale, _scale));
        dc.DrawGeometry(null, Stroke, Arrow);
        dc.DrawRectangle(Theme.Primary, null, Bar);
        dc.Pop();
        // close enough in to stay inside the smaller notch circle
        if (_unseen) dc.DrawEllipse(Dot, null, new Point(Width + 2.5, 3), 3, 3);
    }

    static Geometry Freeze(string data) { var g = Geometry.Parse(data); g.Freeze(); return g; }

    static Pen MakePen()
    {
        var pen = new Pen(Theme.Primary, 14) { StartLineCap = PenLineCap.Square, EndLineCap = PenLineCap.Square, LineJoin = PenLineJoin.Miter };
        pen.Freeze();
        return pen;
    }
}
