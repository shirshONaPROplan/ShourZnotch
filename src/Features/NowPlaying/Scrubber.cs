using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ShourZnotch.Core;

namespace ShourZnotch.Features.NowPlaying;

/// The progress track (251 x 6, shorter when the times need hours) with its round knob. The element is 7 wider
/// at each end so the knob fits.
/// Dragging moves the fill locally; releasing seeks once.
sealed class Scrubber : LiveDrawing
{
    public const double FullTrack = 251, Side = 7;

    readonly Func<double, bool> _tick;
    Spring _fraction = new(0, Springs.Close), _hover = new(0, Springs.Swell);
    bool _gliding, _knob = true, _dragging;
    double _dragged;
    IDisposable? _hold;

    public Scrubber()
    {
        Width = Track + 2 * Side; Height = 28;
        _tick = Tick;
        Cursor = Cursors.Hand;
        Unloaded += (_, _) => { if (!IsLoaded) Cancel(); };
        Redraw();
    }

    public Func<bool> CanDrag = () => false;
    public Func<IDisposable?> Hold = () => null;
    /// The pointer is moving the knob (0..1).
    public Action<double> Dragged = _ => { };
    public Action<double> Released = _ => { };

    public bool Dragging => _dragging;

    double _track = FullTrack;
    /// Length of the drawn track.
    public double Track
    {
        get => _track;
        set
        {
            if (_track == value) return;
            _track = value;
            Width = value + 2 * Side;
            Redraw();
        }
    }

    /// Where playback is, 0..1. knob false: nothing to show (length unknown).
    public void Show(double fraction, bool knob)
    {
        if (_dragging) return;
        fraction = Math.Clamp(fraction, 0, 1);
        bool changed = knob != _knob;
        _knob = knob;
        if (_gliding) _fraction.Target = fraction;
        else if (_fraction.Value != fraction)
        {
            // less than a third of a DIP is not worth a redraw
            if (!changed && Math.Abs(fraction - _fraction.Value) * Track < 0.33) return;
            _fraction.Snap(fraction);
            changed = true;
        }
        if (changed) Redraw();
    }

    /// The next changes are reached with the Close spring (a new track runs the bar back to the start).
    public void Glide()
    {
        if (!IsLoaded || Calm.On) return;
        _gliding = true;
        _fraction.Config = Springs.Close;
        _fraction.Target = 0;
        FrameClock.Run(_tick);
    }

    bool Tick(double dt)
    {
        bool moving = false;
        if (_gliding)
        {
            moving = _fraction.Step(dt, 0.001);
            if (!moving) _gliding = false;
        }
        moving |= _hover.Step(dt, 0.001);
        Redraw();
        return moving;
    }

    void Swell(bool on)
    {
        _hover.Target = on && CanDrag() ? 1 : 0;
        if (Calm.On)
        {
            _hover.Snap(_hover.Target);
            Redraw();
        }
        else FrameClock.Run(_tick);
    }

    double At(MouseEventArgs e) => Math.Clamp((e.GetPosition(this).X - Side) / Track, 0, 1);

    protected override void OnMouseEnter(MouseEventArgs e) => Swell(true);

    protected override void OnMouseLeave(MouseEventArgs e) { if (!_dragging) Swell(false); }

    // every mouse event here is marked handled, so that the island never reads it as a click or a swipe
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (!CanDrag()) return;
        if (!CaptureMouse()) return;
        _dragging = true;
        _gliding = false;
        _hold = Hold();
        Move(At(e));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!_dragging) return;
        e.Handled = true;
        Move(At(e));
    }

    void Move(double fraction)
    {
        _dragged = fraction;
        _fraction.Snap(fraction);
        Redraw();
        Dragged(fraction);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (!_dragging) return;
        _dragging = false;
        Release();
        Released(_dragged);
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        if (_dragging) Cancel();
    }

    void Cancel()
    {
        _dragging = false;
        Release();
    }

    void Release()
    {
        if (IsMouseCaptured) ReleaseMouseCapture();
        _hold?.Dispose();
        _hold = null;
        if (!IsMouseOver) Swell(false);
    }

    protected override void Draw(DrawingContext dc)
    {
        // an unpainted strip would not receive the pointer
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, Track + 2 * Side, 28));
        double hover = Math.Clamp(_hover.Value, 0, 1.1);
        double h = 6 + 2 * hover, y = 14 - h / 2;
        dc.DrawRoundedRectangle(Theme.Tertiary, null, new Rect(Side, y, Track, h), h / 2, h / 2);
        if (!_knob) return;
        double x = Math.Clamp(_fraction.Value, 0, 1) * Track;
        if (x > 0.5) dc.DrawRoundedRectangle(Theme.Primary, null, new Rect(Side, y, x, h), h / 2, h / 2);
        double r = 5 + 2 * hover;
        dc.DrawEllipse(Theme.Primary, null, new Point(Side + x, 14), r, r);
    }
}
