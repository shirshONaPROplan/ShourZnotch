using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ShourZnotch.Core;

namespace ShourZnotch.Features.Tools;

/// A chip for something that cannot be undone: it acts only after being held, filling as it goes, and drains
/// if let go early. The hold takes the same time with "Reduce motion" on; the fill then fades in instead.
sealed class HoldChip
{
    public const double Seconds = 0.8, Drain = 0.2;
    static readonly Color Red = Color.FromArgb(0xB3, 0xFF, 0x45, 0x3A);

    readonly Border _fill = new() { CornerRadius = new CornerRadius(14), Opacity = 0 };
    readonly GradientStop _edge = new(Red, 0), _after = new(Colors.Transparent, 0);
    readonly Action _done;
    readonly Func<double, bool> _tick;
    bool _held;

    public Button Button { get; }
    public double Progress { get; private set; }

    public HoldChip(string text, Action done)
    {
        _done = done;
        _tick = Step;
        _fill.Background = new LinearGradientBrush(new GradientStopCollection { new(Red, 0), _edge, _after, new(Colors.Transparent, 1) }, new Point(0, 0), new Point(1, 0));
        var label = Theme.Text(text, 12.5, FontWeights.SemiBold);
        label.Margin = new Thickness(11, 0, 11, 0);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        var content = new Grid { Children = { _fill, label } };

        // the click itself does nothing: only the whole hold does
        Button = ToolsUi.Flat(content, () => { }, text, 14, Theme.Fill);
        Button.Height = 28;
        Button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Button.VerticalContentAlignment = VerticalAlignment.Stretch;
        Button.PreviewMouseLeftButtonDown += (_, _) => Press();
        Button.PreviewMouseLeftButtonUp += (_, _) => LetGo();
        Button.LostMouseCapture += (_, _) => LetGo();
        Button.MouseLeave += (_, _) => LetGo();
        Button.MouseMove += (_, e) =>
        {
            var at = e.GetPosition(Button);
            if (at.X < 0 || at.Y < 0 || at.X > Button.ActualWidth || at.Y > Button.ActualHeight) LetGo();
        };
        Button.IsVisibleChanged += (_, _) => { if (!Button.IsVisible) LetGo(); };
        Button.Unloaded += (_, _) => LetGo();
    }

    public void Press()
    {
        // from the start every time: what an early release left draining must not count towards this hold
        Progress = 0;
        Show();
        _held = true;
        FrameClock.Run(_tick);
    }

    public void LetGo()
    {
        if (!_held) return;
        _held = false;
        FrameClock.Run(_tick);
    }

    bool Step(double dt)
    {
        Progress = _held ? Math.Min(1, Progress + dt / Seconds) : Math.Max(0, Progress - dt / Drain);
        bool fired = _held && Progress >= 1 - 1e-9;
        if (fired) { _held = false; Progress = 0; }
        Show();
        if (fired) _done();
        return _held || Progress > 0;
    }

    void Show()
    {
        bool still = FrameClock.Reduced;
        _edge.Offset = _after.Offset = still ? 1 : Progress;
        _fill.Opacity = still ? Progress : Progress > 0 ? 1 : 0;
    }
}
