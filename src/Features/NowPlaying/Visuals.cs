using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ShourZnotch.Core;

namespace ShourZnotch.Features.NowPlaying;

/// An element drawn into its own drawing group, so that redrawing it never runs layout.
abstract class LiveDrawing : FrameworkElement
{
    readonly DrawingGroup _group = new();

    protected override void OnRender(DrawingContext dc) => dc.DrawDrawing(_group);

    protected void Redraw()
    {
        using var dc = _group.Open();
        Draw(dc);
    }

    protected abstract void Draw(DrawingContext dc);
}

/// "Reduce motion" (ShourZnotch's own switch or Windows' animation setting): our springs and slides stop, and what
/// changes fades over 120 ms instead.
static class Calm
{
    static Func<bool> _check = () => !SystemParameters.ClientAreaAnimation;
    public static bool On => _check();

    public static void Follow(ISettingsStore settings)
    {
        var general = settings.Get<GeneralSettings>(GeneralSettings.Section);      // the one live instance
        _check = () => general.ReduceMotion || !SystemParameters.ClientAreaAnimation;
    }
}

/// A 0 to 1 progress (ease-out) driven by the island's frame clock. Not loaded (snapshots) it jumps to the end.
sealed class Motion
{
    readonly FrameworkElement _owner;
    readonly Action<double> _apply;
    readonly Func<double, bool> _tick;
    double _t = 1, _duration = 0.001;

    public Motion(FrameworkElement owner, Action<double> apply)
    {
        _owner = owner;
        _apply = apply;
        _tick = Tick;
    }

    public bool Running => _t < 1;

    public void Start(double seconds)
    {
        if (!_owner.IsLoaded) { Finish(); return; }
        _duration = Calm.On ? 0.12 : Math.Max(0.001, seconds);
        _t = 0;
        _apply(0);
        FrameClock.Run(_tick);
    }

    public void Finish()
    {
        _t = 1;
        _apply(1);
    }

    bool Tick(double dt)
    {
        if (_t >= 1) return false;
        _t = Math.Min(1, _t + dt / _duration);
        _apply(_t);
        return _t < 1;
    }

    public static double EaseOut(double t) => 1 - Math.Pow(1 - Math.Clamp(t, 0, 1), 3);
}
