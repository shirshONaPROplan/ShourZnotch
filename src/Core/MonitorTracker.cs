using System.Windows.Threading;

namespace ShourZnotch.Core;

/// Which screen the island belongs on. The pointer is looked at four times a second (no mouse hook), the island
/// moves once it has stayed 0.4 s on another screen, and after five quiet minutes it looks only once a second.
sealed class MonitorTracker : IDisposable
{
    static readonly TimeSpan Fast = TimeSpan.FromMilliseconds(250), Deciding = TimeSpan.FromMilliseconds(100), Slow = TimeSpan.FromSeconds(1);
    public const long MoveAfter = 400, SlowAfter = 5 * 60 * 1000;

    readonly DispatcherTimer _timer = new(DispatcherPriority.Normal) { Interval = Fast };
    nint _candidate;
    long _since, _changed;

    // test seams: where the pointer is, which screen that is, and the clock
    internal Func<Native.POINT?> Cursor = () => Native.GetCursorPos(out var p) ? p : null;
    internal Func<Native.POINT, nint> ScreenAt = p => Native.MonitorFromPoint(p, 2 /* nearest */);
    internal Func<nint> Primary = () => Native.MonitorFromPoint(default, 1 /* primary */);
    internal Func<long> Now = () => Environment.TickCount64;

    public MonitorTracker() => _timer.Tick += (_, _) => Log.Try("screen", Poll);

    /// The screen the island is on. 0 until Start.
    public nint Current { get; private set; }
    public event Action? Moved;
    /// True while the island must stay where it is (something open on it).
    public Func<bool> Busy { get; set; } = () => false;
    public bool Following { get; private set; }
    internal TimeSpan Interval => _timer.Interval;

    public void Start(bool follow)
    {
        Following = follow;
        _changed = Now();
        _candidate = 0;
        var screen = follow && Cursor() is { } p ? ScreenAt(p) : Primary();
        _timer.Interval = Fast;
        // with one screen there is nowhere to follow to; a second one arriving calls Refresh
        if (follow && System.Windows.Forms.SystemInformation.MonitorCount > 1) _timer.Start(); else _timer.Stop();
        Move(screen);
    }

    /// Screens were added, removed or rearranged: look again from scratch.
    public void Refresh()
    {
        Current = 0;
        Start(Following);
    }

    internal void Poll()
    {
        if (!Following || Cursor() is not { } point) return;
        long now = Now();
        var screen = ScreenAt(point);
        if (screen == Current || Busy())
        {
            _candidate = 0;
            Pace(now - _changed >= SlowAfter ? Slow : Fast);
            return;
        }
        if (screen != _candidate) { _candidate = screen; _since = now; Pace(Deciding); return; }
        if (now - _since < MoveAfter) return;
        _candidate = 0;
        _changed = now;
        Pace(Fast);
        Move(screen);
    }

    void Pace(TimeSpan interval) { if (_timer.Interval != interval) _timer.Interval = interval; }

    void Move(nint screen)
    {
        if (screen == Current) return;
        Current = screen;
        Moved?.Invoke();
    }

    public void Dispose() => _timer.Stop();
}
