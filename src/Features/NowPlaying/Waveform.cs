using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using ShourZnotch.Core;
using ShourZnotch.Features.Audio;

namespace ShourZnotch.Features.NowPlaying;

/// Five bars that move with the sound while playing and rest as dots when paused. A shared element, 26 x 20.
sealed class Waveform : LiveDrawing
{
    const double W = 26, H = 20, BarWidth = W / 8.2, Pitch = BarWidth * 1.8, Start = (W - (Pitch * 4 + BarWidth)) / 2, Rest = 0.16;
    static readonly double[] Weight = { 0.70, 1.00, 0.85, 0.95, 0.50 };
    static readonly double[] Hertz = { 2.1, 2.9, 1.7, 3.3, 2.5 };
    static readonly double[] Sample = { 0.55, 0.90, 0.70, 1.00, 0.45 };
    /// GainFloor: a band weaker than this moves its bar only part of the way, so that silence stays at rest.
    const double GainFloor = 0.0005, Silent = 0.000001;

    readonly NowPlayingModel _model;
    readonly Func<float>? _peak;
    readonly ISoundBands? _bands;
    readonly float[] _sound = new float[5];
    readonly double[] _gain = new double[5];
    double _silentFor;
    readonly double[] _level = new double[5], _drawn = new double[5];
    readonly SolidColorBrush _brush;
    readonly DispatcherTimer _timer = new(DispatcherPriority.Normal);
    readonly Stopwatch _clock = new();
    readonly Motion _blend;
    Color _from, _to;
    readonly Func<double, bool> _inFrame;
    double _time, _peakMax = 0.02;
    bool _playing;

    /// peak: loudness 0..1 (negative = unknown). Null in sample scenes.
    /// bands: the real sound, bass to treble. Without it the bars make up their own movement from the loudness.
    public Waveform(NowPlayingModel model, Func<float>? peak, ISoundBands? bands = null)
    {
        _model = model;
        _peak = peak;
        _bands = bands;
        Width = W; Height = H;
        _playing = model.Playing;
        _from = _to = model.BarColour;
        _brush = new SolidColorBrush(_to);
        _blend = new Motion(this, t => _brush.Color = Blend(_from, _to, t));
        _inFrame = _ => { Redraw(); return false; };
        Pose();
        _timer.Tick += (_, _) => Tick();
        Loaded += (_, _) => { Decor.Changed -= Held; Decor.Changed += Held; Run(); };
        Unloaded += (_, _) => { if (IsLoaded) return; Decor.Changed -= Held; StopTimer(); };
        IsVisibleChanged += (_, _) => { if (IsVisible) Run(); else StopTimer(); };
        model.Changed += OnChanged;
    }

    /// True while the bar timer runs (used by tests).
    public bool Ticking => _timer.IsEnabled;
    /// How tall a bar stands, 0..1 (used by tests).
    internal double Level(int bar) => _level[bar];

    /// The still picture used before the element is on screen.
    void Pose()
    {
        for (int i = 0; i < 5; i++) _level[i] = _playing ? Sample[i] : Rest;
        Redraw();
    }

    void OnChanged()
    {
        if (_model.BarColour != _to)
        {
            _from = _brush.Color;
            _to = _model.BarColour;
            _blend.Start(0.4);
        }
        if (_model.Playing == _playing) return;
        _playing = _model.Playing;
        if (IsLoaded) Run();
        else Pose();
    }

    /// A locked screen holds a still picture. Light mode only slows the bars: a song that plays should be seen to.
    void Held()
    {
        if (Decor.Locked) { StopTimer(); Pose(); return; }
        _timer.Interval = Pace();
        if (IsLoaded) Run();
    }

    /// About 32 a second on mains; 16 on battery and in light mode. Every redraw makes Windows copy the see-through
    /// window: measured here, 31 ms ticks cost 4.3% of one core (about 0.3% of the processor).
    static TimeSpan Pace() => TimeSpan.FromMilliseconds(Decor.Light
        || global::System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == global::System.Windows.Forms.PowerLineStatus.Offline ? 62 : 31);

    void Run()
    {
        if (Decor.Locked) { Pose(); return; }
        if (!_playing && Resting()) return;
        if (_timer.IsEnabled || (IsLoaded && !IsVisible)) return;      // out of sight: nothing moves or listens
        _timer.Interval = Pace();
        _clock.Restart();
        _silentFor = 0;
        _bands?.Start();            // the sound is only listened to while the bars are moving
        _timer.Start();
    }

    void StopTimer()
    {
        _timer.Stop();
        _bands?.Stop();
    }

    bool Resting()
    {
        foreach (var level in _level) if (level != Rest) return false;
        return true;
    }

    void Tick()
    {
        double dt = Math.Min(0.1, _clock.Elapsed.TotalSeconds);
        _clock.Restart();
        Step(dt);
    }

    /// One tick of movement, dt seconds long. Tests call it by hand.
    internal void Step(double dt)
    {
        _time += dt;

        bool real = _playing && Hear(dt);
        double loud = 0;
        if (_playing && !real)
        {
            float peak = _peak?.Invoke() ?? -1;
            if (peak < 0) loud = 0.6;                       // no meter: still look alive
            else
            {
                // automatic gain, so that quiet music still moves
                _peakMax = Math.Max(peak, Math.Max(_peakMax * 0.995, 0.02));
                loud = peak / _peakMax;
            }
        }

        bool redraw = false;
        for (int i = 0; i < 5; i++)
        {
            double target = !_playing ? Rest
                : real ? Rest + (1 - Rest) * Math.Min(1, _sound[i] / _gain[i])
                : Math.Clamp(Rest + (1 - Rest) * loud * Weight[i] * (0.6 + 0.4 * Math.Sin(2 * Math.PI * Hertz[i] * _time + 1.3 * i)), Rest, 1);
            double tau = !_playing ? 0.085 : target > _level[i] ? 0.045 : 0.140;
            _level[i] += (target - _level[i]) * (1 - Math.Exp(-dt / tau));
            if (!_playing && _level[i] - Rest < 0.01) _level[i] = Rest;
            redraw |= Math.Abs(_level[i] - _drawn[i]) * H > 0.5 || (_level[i] == Rest && _drawn[i] != Rest);
        }
        if (redraw)
        {
            // while the island is moving, draw as part of its next frame instead of asking for one in between
            if (FrameClock.IsRunning) FrameClock.Run(_inFrame);
            else Redraw();
        }
        if (!_playing && Resting()) StopTimer();
    }

    /// Takes the five bands. False: move the made-up way instead, because there are no bands, or they have
    /// been empty for a second while the meter hears something (protected sound reads as silence).
    bool Hear(double dt)
    {
        if (_bands == null || !_bands.Read(_sound)) return false;
        bool any = false;
        for (int i = 0; i < 5; i++)
        {
            // each bar has its own slow automatic gain, so that the weaker treble moves too
            _gain[i] = Math.Max(_sound[i], Math.Max(_gain[i] * 0.995, GainFloor));
            any |= _sound[i] > Silent;
        }
        if (any) _silentFor = 0;
        else if (_silentFor < 1) _silentFor = (_peak?.Invoke() ?? -1) > 0.01f ? _silentFor + dt : 0;
        return _silentFor < 1;
    }

    protected override void Draw(DrawingContext dc)
    {
        for (int i = 0; i < 5; i++)
        {
            double h = Math.Max(BarWidth, H * _level[i]);   // at rest a round dot
            dc.DrawRoundedRectangle(_brush, null, new Rect(Start + i * Pitch, (H - h) / 2, BarWidth, h), BarWidth / 2, BarWidth / 2);
            _drawn[i] = _level[i];
        }
    }

    static Color Blend(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * t), (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));
}
