using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using ShourZnotch.Core;

namespace ShourZnotch.Features.NowPlaying;

/// The buttons of the expanded view. A button that cannot be used is dimmed but still takes the click:
/// a disabled one would let it fall through to the island, which would open the player.
sealed class ControlButton
{
    readonly FrameworkElement _content;
    readonly ScaleTransform _scale = new(1, 1);
    readonly Func<double, bool> _tick;
    Spring _press = new(1, Springs.Swell);

    public Button Button { get; }
    public bool Usable { get; private set; } = true;

    public ControlButton(FrameworkElement content, double hit, string name, Action click)
    {
        _content = content;
        // its own picture presses further than other buttons do, so the face does not dip as well
        Button = Theme.IconButton("", 1, hit, name, () => { if (Usable) click(); }, dips: false);
        Button.Content = content;
        Button.ToolTip = null;
        Button.Focusable = false;
        content.RenderTransformOrigin = new Point(0.5, 0.5);
        content.RenderTransform = _scale;
        _tick = dt =>
        {
            bool more = _press.Step(dt, 0.001);
            _scale.ScaleX = _scale.ScaleY = _press.Value;
            return more;
        };
        Button.PreviewMouseLeftButtonDown += (_, _) => Press(Usable ? 0.86 : 1);
        Button.PreviewMouseLeftButtonUp += (_, _) => Press(1);
        Button.LostMouseCapture += (_, _) => Press(1);
    }

    void Press(double to)
    {
        if (Calm.On) return;
        _press.Target = to;
        FrameClock.Run(_tick);
    }

    public void SetUsable(bool usable)
    {
        if (usable == Usable) return;
        Usable = usable;
        _content.Opacity = usable ? 1 : 0.35;
        Button.Cursor = usable ? Cursors.Hand : Cursors.Arrow;
    }

    /// Previous or next as on the iPhone: a 2.5 wide rounded bar and a filled triangle, 20 x 20 in total.
    public static FrameworkElement Skip(bool forward)
    {
        var canvas = new Canvas { Width = 20, Height = 20 };
        var bar = new Rectangle { Width = 2.5, Height = 20, RadiusX = 1.25, RadiusY = 1.25, Fill = Theme.Primary };
        Canvas.SetLeft(bar, forward ? 17.5 : 0);
        canvas.Children.Add(bar);
        canvas.Children.Add(new Path
        {
            Data = Geometry.Parse(forward ? "M0.75,1 L14.5,10 L0.75,19 Z" : "M19.25,1 L5.5,10 L19.25,19 Z"),
            Fill = Theme.Primary, Stroke = Theme.Primary, StrokeThickness = 1.5, StrokeLineJoin = PenLineJoin.Round,
        });
        return canvas;
    }
}
