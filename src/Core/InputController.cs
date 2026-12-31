using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ShourZnotch.Core;

/// Pointer, wheel, keyboard and file drag input, turned into the gestures of DESIGN 3.
sealed class InputController : IDisposable
{
    readonly IslandWindow _window;
    readonly IslandSurface _surface;
    readonly IslandController _controller;
    readonly IServiceHub _services;
    // Normal priority: a default (Background) timer is starved while the island is animating
    readonly DispatcherTimer _poll = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(100) };
    readonly DispatcherTimer _hold = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(300) };
    readonly DispatcherTimer _dragOpen = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(500) };
    readonly DispatcherTimer _dragGone = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(400) };

    long _awaySince;
    bool _pressed, _used;
    Point _pressAt, _pointer;
    LiveActivity? _pressCircle;
    Action? _pressMark;
    bool _stale;        // pressed just as something else took this spot
    IDisposable? _dragHold;
    int _wheel, _wheelSideways;
    readonly OutsideClick _outside = new();

    public InputController(IslandWindow window, IslandController controller, IServiceHub services)
    {
        _window = window;
        _surface = window.Surface;
        _controller = controller;
        _services = services;

        _poll.Tick += (_, _) => Log.Try("pointer", Poll);
        _hold.Tick += (_, _) => Log.Try("hold", OnHold);
        _dragOpen.Tick += (_, _) => { _dragOpen.Stop(); _controller.OpenPanel("shelf"); };
        _dragGone.Tick += (_, _) => Log.Try("drag", OnDragGone);
        _controller.Watch += Watch;
        _controller.MouseHeld = () => Native.GetAsyncKeyState(1) < 0 || Native.GetAsyncKeyState(2) < 0;

        _surface.MouseMove += OnMove;
        _surface.MouseEnter += OnMove;
        _surface.PreviewMouseLeftButtonDown += OnPreviewDown;
        _surface.Panel.HeaderWheel += delta => _controller.Wheel(Notches(ref _wheel, delta), false, true);
        _surface.MouseLeftButtonDown += OnDown;
        _surface.MouseLeftButtonUp += OnUp;
        _surface.LostMouseCapture += OnLostCapture;
        _surface.MouseWheel += OnWheel;
        _surface.MouseRightButtonUp += OnRightUp;
        _window.KeyDown += OnKey;
        _surface.PreviewMouseWheel += OnPanelWheel;
        _window.MouseButton += OnAnyButton;
        _controller.StateChanged += (_, _) => _window.WatchClicks(_controller.IsOpen);

        _surface.AllowDrop = true;
        _surface.DragEnter += OnDragOver;
        _surface.DragOver += OnDragOver;
        _surface.DragLeave += OnDragLeave;
        // handled drops too, so that the drag still ends when a page takes one
        _surface.AddHandler(UIElement.DropEvent, new DragEventHandler(OnDrop), handledEventsToo: true);
    }

    public event Action? MenuRequested;

    void Watch()
    {
        if (!_poll.IsEnabled) { _awaySince = 0; _poll.Start(); }
    }

    // ---------- hover ----------

    void OnMove(object sender, MouseEventArgs e)
    {
        _pointer = e.GetPosition(_surface);
        if (_pressed && !_used) CheckSwipe();
        // while captured the events keep coming after the pointer has left the shape
        if (_surface.IsMouseCaptured && !InZone(_pointer)) return;
        _awaySince = 0;
        _controller.PointerOnMark((_surface.MarkAt(_pointer) ?? _surface.TimeAt(_pointer)) != null);
        _controller.PointerOver(_surface.Circles.Hit(_pointer));
        _controller.PointerMoved(_pointer);
        Watch();
    }

    /// The body grown by 6 DIP at the sides and bottom and reaching up to the screen edge, plus the circles,
    /// plus the way from the outer circle to the card it opened.
    /// Without the strip above the pill, a pointer resting at the screen edge would open and close it for ever.
    bool InZone(Point p)
    {
        var now = _surface.BodyBounds;
        var next = _surface.TargetBounds;
        var zone = Rect.Union(now, next);
        zone = new Rect(zone.Left - 6, 0, zone.Width + 12, zone.Bottom + 6);
        return zone.Contains(p) || _surface.Circles.Hit(p) != null || _surface.OnWayFromOuter(p);
    }

    bool InZone(out Point p)
    {
        p = default;
        if (!Native.GetCursorPos(out var cursor) || PresentationSource.FromVisual(_surface) == null) return false;
        p = _surface.PointFromScreen(new Point(cursor.X, cursor.Y));
        return InZone(p);
    }

    void Poll()
    {
        if (!_window.SeeThrough && InZone(out var p))
        {
            _awaySince = 0;
            _controller.PointerOnMark((_surface.MarkAt(p) ?? _surface.TimeAt(p)) != null);
            _controller.PointerStillNear(_surface.Circles.Hit(p));
            return;
        }
        if (_pressed) return;
        long now = Environment.TickCount64;
        if (_awaySince == 0) _awaySince = now;
        bool more = _controller.PointerAway(TimeSpan.FromMilliseconds(now - _awaySince));
        if (!more) _poll.Stop();
    }

    // ---------- click, hold, swipe ----------

    static bool IsInteractive(object? source)
    {
        for (var d = source as DependencyObject; d != null && d is not IslandSurface; d = Parent(d))
            if (d is ButtonBase or Slider or Thumb or ScrollBar or ScrollViewer or TextBoxBase or PasswordBox or ItemsControl)
                return true;
        return false;
    }

    static DependencyObject? Parent(DependencyObject d) =>
        d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);

    /// A click into a text box takes the keyboard again, for example on a pinned panel after working elsewhere.
    void OnPreviewDown(object sender, MouseButtonEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d != null && d is not IslandSurface; d = Parent(d))
            if (d is TextBoxBase or PasswordBox) { _window.RequestKeyboard(); return; }
    }

    void OnDown(object sender, MouseButtonEventArgs e)
    {
        // buttons, sliders, lists and scroll areas look after themselves: no click, hold or swipe from them
        if (IsInteractive(e.OriginalSource)) return;
        _pressAt = _pointer = e.GetPosition(_surface);
        _pressCircle = _surface.Circles.Hit(_pressAt);
        _pressed = true;
        _used = false;
        _surface.CaptureMouse();
        _pressMark = _surface.MarkAt(_pressAt) ?? _surface.TimeAt(_pressAt);
        _controller.SetPressed(true, _pressCircle);
        if (_pressCircle == null) _surface.Press(_pressAt);
        long now = Environment.TickCount64;
        _stale = _pressMark == null && (now - _surface.AlertSince < 400 || now - _surface.ShapeSince < 300);
        if (_pressMark == null) _hold.Start();
        e.Handled = true;
    }

    void CheckSwipe()
    {
        var d = _pointer - _pressAt;
        if (d.Length > 8) _hold.Stop();
        if (Math.Abs(d.X) <= 24 && Math.Abs(d.Y) <= 24) return;
        _used = true;
        _controller.Swipe(Math.Abs(d.Y) >= Math.Abs(d.X)
            ? (d.Y < 0 ? SwipeDirection.Up : SwipeDirection.Down)
            : (d.X < 0 ? SwipeDirection.Left : SwipeDirection.Right));
    }

    void OnHold()
    {
        _hold.Stop();
        if (!_pressed || _used || (_pointer - _pressAt).Length > 8) return;
        _used = true;
        _controller.Hold(_pressCircle);
    }

    void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (!_pressed) return;
        bool click = !_used && InZone(e.GetPosition(_surface));
        var circle = _pressCircle;
        var mark = _pressMark;
        Release();
        if (click && mark != null) _controller.ClickMark(mark);
        else if (click && !_stale) _controller.Click(circle, e.GetPosition(_surface));
        e.Handled = true;
    }

    void OnLostCapture(object sender, MouseEventArgs e)
    {
        if (_pressed && !_surface.IsMouseCaptured) Release();
    }

    void Release()
    {
        _pressed = false;
        _hold.Stop();
        if (_surface.IsMouseCaptured) _surface.ReleaseMouseCapture();
        _controller.SetPressed(false);
    }

    // ---------- wheel, right-click, keys ----------

    bool OverHeader() => _surface.State == IslandState.Panel
        && Mouse.GetPosition(_surface).Y < _surface.BodyBounds.Top + Metrics.PanelHeader;

    static int Notches(ref int total, int delta)
    {
        if (Math.Sign(delta) != Math.Sign(total)) total = 0;
        total += delta;
        int steps = total / 120;
        total -= steps * 120;
        return steps;
    }

    void OnWheel(object sender, MouseWheelEventArgs e)
    {
        _controller.Wheel(Notches(ref _wheel, e.Delta), false, OverHeader());
        e.Handled = true;
    }

    /// In the open panel the wheel turns the pages wherever there is nothing for it to scroll: down goes right.
    void OnPanelWheel(object sender, MouseWheelEventArgs e)
    {
        if (_surface.State != IslandState.Panel || OverHeader() || TakesWheel(e.OriginalSource)) return;
        e.Handled = true;
        _controller.TurnPage(Notches(ref _wheel, e.Delta));
    }

    static bool TakesWheel(object source)
    {
        for (var d = source as DependencyObject; d != null && d is not IslandSurface; d = Parent(d))
            if (d is Slider or ComboBox || d is ScrollViewer { ScrollableHeight: > 0 })
                return true;
        return false;
    }

    void OnAnyButton(bool down)
    {
        if (!Native.GetCursorPos(out var at)) return;
        Native.GetWindowThreadProcessId(Native.WindowFromPoint(at), out var owner);
        // ShourZnotch's own menus, lists and settings window are not "outside"
        bool outside = owner != Environment.ProcessId && !InZone(out _);
        if (_outside.Button(down, outside, new Point(at.X, at.Y))) _controller.ClickedOutside();
    }

    /// From WM_MOUSEHWHEEL; WPF never raises an event for it.
    public void SidewaysWheel(int delta) => _controller.Wheel(Notches(ref _wheelSideways, delta), true, OverHeader());

    void OnRightUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (!_controller.RightClick()) MenuRequested?.Invoke();
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        _controller.Escape();
        e.Handled = true;
    }

    // ---------- file drag ----------

    bool Accepts(DragEventArgs e) =>
        e.Data.GetDataPresent(DataFormats.FileDrop) && _controller.Mode != WindowMode.FullScreen
        && (_services.Get<IShelfService>() != null);

    void OnDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!Accepts(e)) { e.Effects = DragDropEffects.None; return; }
        e.Effects = e.AllowedEffects & DragDropEffects.Copy;
        if (e.Effects == DragDropEffects.None) e.Effects = e.AllowedEffects & DragDropEffects.Link;
        _dragGone.Stop();
        if (_dragHold != null) return;
        _dragHold = _controller.HoldOpen();
        _controller.PointerOver(null);
        if (_services.Get<IShelfService>() != null) _dragOpen.Start();     // no shelf, no shelf page: it only swells
        Watch();
    }

    void OnDragLeave(object sender, DragEventArgs e)
    {
        // the shape changes under the pointer and raises false leaves, so check again shortly
        _dragGone.Stop();
        _dragGone.Start();
    }

    void OnDrop(object sender, DragEventArgs e)
    {
        if (!e.Handled)
        {
            e.Handled = true;
            if (Accepts(e) && e.Data.GetData(DataFormats.FileDrop) is string[] paths)
                Dropped(_services, paths, () => _controller.OpenPanel("shelf"));
        }
        EndDrag();
    }

    /// Dropped files go on the shelf, if it is switched on.
    internal static void Dropped(IServiceHub services, string[] paths, Action openShelf)
    {
        if (services.Get<IShelfService>() is { } shelf)
        {
            openShelf();
            Log.Try("shelf add", () => shelf.Add(paths));
        }
    }

    /// No drag-over for a while. If the button is still down over the island (Esc was pressed, or a child
    /// raised a false leave) look again later, otherwise let the island close.
    void OnDragGone()
    {
        if (InZone(out _) && (Native.GetAsyncKeyState(1) < 0 || Native.GetAsyncKeyState(2) < 0)) return;
        EndDrag();
    }

    void EndDrag()
    {
        _dragOpen.Stop();
        _dragGone.Stop();
        _dragHold?.Dispose();
        _dragHold = null;
    }

    public void Dispose()
    {
        _poll.Stop(); _hold.Stop();
        EndDrag();
    }
}
