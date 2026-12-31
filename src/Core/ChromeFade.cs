using System.Windows;
using System.Windows.Threading;

namespace ShourZnotch.Core;

/// Over Chrome the island turns see-through as the pointer nears it, and clicks go to the tabs underneath.
/// The pointer is only looked at while Chrome is under the island.
sealed class ChromeFade : IDisposable
{
    // how close counts: past the side circles and a little below, so it has faded before the pointer arrives
    const double Side = 2 * (Metrics.DetachedSize + Metrics.DetachedGap) + 40, Below = 40, Slack = 16;
    readonly DispatcherTimer _timer = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(60) };
    readonly IslandWindow _window;
    bool _near, _ctrl;

    public ChromeFade(IslandWindow window)
    {
        _window = window;
        _timer.Tick += (_, _) => Log.Try("chrome fade", Tick);
    }

    public void Watch(bool overChrome)
    {
        if (overChrome) { _timer.Start(); return; }
        _timer.Stop();
        _window.SeeThrough = false;
        _near = _ctrl = false;
    }

    void Tick()
    {
        var surface = _window.Surface;
        if (!Native.GetCursorPos(out var cursor) || PresentationSource.FromVisual(surface) == null) return;
        var pointer = surface.PointFromScreen(new Point(cursor.X, cursor.Y));
        var body = Rect.Union(surface.BodyBounds, surface.TargetBounds);
        bool near = Fades(surface.State, pointer, body, _near, surface.Circles.RightExtra);
        _ctrl = Held(near, _near, Native.GetAsyncKeyState(0x11 /* Ctrl */) < 0, _ctrl);
        _near = near;
        _window.SeeThrough = !_ctrl && near && !Usable(surface.Circles.Hit(pointer, 10), surface.MarkHolds(pointer, 10));
    }

    /// Ctrl held on the way in keeps the island solid until the pointer leaves. Pressed only once there, it is
    /// Chrome's own Ctrl+click on a tab.
    public static bool Held(bool near, bool wasNear, bool ctrlDown, bool held) => near && (wasNear ? held : ctrlDown);

    /// Downloads, Claude, and anything waiting for a click, stay usable over Chrome: solid just before the pointer reaches them.
    public static bool Usable(LiveActivity? circle, bool onMark) => onMark || circle?.Id is "downloads" or "claude";

    /// The panel, an opened activity and an alert with buttons stay solid: the user asked for those.
    /// Once faded, the pointer has to go a little further away, so that it does not flicker at the edge.
    public static bool Fades(IslandState state, Point pointer, Rect body, bool faded, double further = 0)
    {
        if (state is not (IslandState.Idle or IslandState.Compact or IslandState.Line or IslandState.AlertWide)) return false;
        double slack = faded ? Slack : 0;
        return pointer.X >= body.Left - Side - slack && pointer.X <= body.Right + Side + further + slack
            && pointer.Y <= body.Bottom + Below + slack;
    }

    public void Dispose() => _timer.Stop();
}
