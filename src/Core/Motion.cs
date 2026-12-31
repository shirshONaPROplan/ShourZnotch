using System.Windows.Media;

namespace ShourZnotch.Core;

/// SwiftUI-style spring: response (seconds) and damping fraction; mass = 1.
public readonly record struct SpringConfig(double Response, double Damping)
{
    public double Stiffness => Math.Pow(2 * Math.PI / Response, 2);
    public double Friction => 4 * Math.PI * Damping / Response;
}

public static class Springs
{
    public static readonly SpringConfig Relaxed = new(0.42, 0.80);    // k 223.8, c 23.9: how it opened at first
    public static readonly SpringConfig Quick = new(0.32, 0.80);      // k 385.5, c 31.4
    /// How the island grows. Settings, "Open faster".
    public static SpringConfig Open = Quick;
    public static readonly SpringConfig Close = new(0.38, 0.92);      // k 273.4, c 30.4
    public static readonly SpringConfig Alert = new(0.40, 0.74);      // k 246.7, c 23.2
    public static readonly SpringConfig Swell = new(0.28, 0.72);      // k 503.5, c 32.3
    public static readonly SpringConfig Detach = new(0.46, 0.72);     // k 186.6, c 19.7
    public static readonly SpringConfig Icon = new(0.30, 0.82);       // k 438.6, c 34.3
}

/// Exact (closed form) spring step: stable at any dt, keeps velocity when Target changes mid-flight.
public struct Spring
{
    public double Value, Velocity, Target;
    public SpringConfig Config;

    public Spring(double value, SpringConfig config) { Value = Target = value; Velocity = 0; Config = config; }

    public readonly bool IsAtRest => Value == Target && Velocity == 0;

    public void Snap(double value) { Value = Target = value; Velocity = 0; }

    /// Returns true while still moving. restValue is the snap distance (0.05 for DIPs, 0.001 for 0..1 values).
    public bool Step(double dt, double restValue = 0.05)
    {
        if (IsAtRest) return false;
        double w0 = 2 * Math.PI / Config.Response, z = Config.Damping;
        double x0 = Value - Target, v0 = Velocity, x, v;
        if (z < 0.9999)
        {
            double wd = w0 * Math.Sqrt(1 - z * z), e = Math.Exp(-z * w0 * dt);
            double c = Math.Cos(wd * dt), s = Math.Sin(wd * dt);
            double b = (v0 + z * w0 * x0) / wd;
            x = e * (x0 * c + b * s);
            v = e * ((b * wd - z * w0 * x0) * c - (x0 * wd + z * w0 * b) * s);
        }
        else
        {
            double e = Math.Exp(-w0 * dt), b = v0 + w0 * x0;
            x = e * (x0 + b * dt);
            v = e * (b - w0 * (x0 + b * dt));
        }
        Value = Target + x; Velocity = v;
        if (Math.Abs(x) < restValue && Math.Abs(v) < restValue * 20) { Value = Target; Velocity = 0; }
        return !IsAtRest;
    }
}

/// One shared CompositionTarget.Rendering subscription, attached only while something is animating.
public static class FrameClock
{
    static readonly List<Func<double, bool>> Ticks = new();
    static readonly List<Func<double, bool>> Pass = new();
    static TimeSpan _last;
    static bool _attached;

    /// tick receives dt in seconds and returns false when finished. Adding the same delegate twice is a no-op. UI thread.
    public static void Run(Func<double, bool> tick)
    {
        if (Ticks.Contains(tick)) return;
        Ticks.Add(tick);
        if (_attached) return;
        _attached = true; _last = TimeSpan.Zero;
        CompositionTarget.Rendering += OnRendering;
    }

    public static bool IsRunning => _attached;

    /// "Reduce motion", for the small movements inside buttons. Set by the app.
    public static bool Reduced;

    static void OnRendering(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _last) return;                       // WPF can raise Rendering twice for one frame
        double dt = _last == TimeSpan.Zero ? 1.0 / 120 : Math.Min((now - _last).TotalSeconds, 0.05);
        _last = now;
        Advance(dt);
    }

    /// One frame of everything that is moving. Tests and snapshots call it by hand.
    internal static void Advance(double dt)
    {
        Pass.Clear(); Pass.AddRange(Ticks);
        foreach (var t in Pass) if (!t(dt)) Ticks.Remove(t);
        if (Ticks.Count == 0 && _attached) { CompositionTarget.Rendering -= OnRendering; _attached = false; }
    }
}