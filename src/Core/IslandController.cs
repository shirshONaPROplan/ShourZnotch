using System.Windows.Controls;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ShourZnotch.Core;

enum SwipeDirection { Up, Down, Left, Right }

/// Decides which state the island is in from the window mode, the pointer and the activities (DESIGN 3 and 4.8),
/// and drives the surface. Everything runs on the UI thread.
sealed class IslandController
{
    enum Opened { None, Expanded, Panel }

    readonly IslandSurface _surface;
    readonly ActivityManager _manager;
    readonly ISettingsStore _store;
    readonly GeneralSettings _general;
    readonly Dispatcher _dispatcher;
    // Normal priority: a default (Background) timer is starved while the island is animating
    readonly DispatcherTimer _hoverTimer = new(DispatcherPriority.Normal), _peekTimer = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(2.5) };
    readonly Dictionary<string, Color> _indicators = new();
    readonly Dictionary<string, IslandMark> _marks = new();
    bool _onMark;
    Point _restAt;
    const double SamePlace = 12;
    bool _movedOn = true;    // the pointer has left the spot it rested on when that card opened
    Point _openedAt;    // where the pointer rested when the open card was opened
    /// Whether a mouse button is down anywhere: something is being dragged, so nothing opens by itself.
    public Func<bool> MouseHeld = () => false;
    readonly DispatcherTimer _besideAway = new(DispatcherPriority.Normal);
    readonly HashSet<LiveActivity> _preloaded = new();

    IReadOnlyList<PanelPage> _pages = Array.Empty<PanelPage>();
    Opened _open;
    WindowMode _mode;
    string? _pageId;
    bool _hover, _pressed, _revealed, _peeking, _noHoverExpand, _pinned, _entered, _updating, _again;
    LiveActivity? _circle, _pressCircle;
    /// The activity whose circle was opened: it has the middle only while the island stays expanded.
    LiveActivity? _focus;
    int _holds;
    long _lastStep;

    public IslandController(IslandSurface surface, ActivityManager manager, ISettingsStore store, Dispatcher dispatcher)
    {
        _surface = surface;
        _manager = manager;
        _store = store;
        _dispatcher = dispatcher;
        _general = store.Get<GeneralSettings>(GeneralSettings.Section);

        _hoverTimer.Tick += (_, _) => Log.Try("hover", OnHoverTimer);
        _peekTimer.Tick += (_, _) => { _peekTimer.Stop(); _peeking = false; Update(); };
        _manager.Changed += (_, _) => Log.Try("island update", Update);
        _manager.PeekWanted += _ => Peek();
        _manager.Removed += a => { _preloaded.Remove(a); _surface.Forget(a); };
        _surface.TimeClicked = () => OpenPanel();
        _besideAway.Tick += (_, _) => AfterBeside();
        _surface.Panel.PageRequested += SelectPage;
        _surface.Panel.PinClicked += () => { _pinned = !_pinned; _surface.Panel.Pinned = _pinned; };
        _surface.Panel.SettingsClicked += () => { Collapse(); SettingsRequested?.Invoke(); };
    }

    public IslandState State { get; private set; } = IslandState.Idle;
    public event EventHandler? StateChanged;
    public event Action? SettingsRequested;
    /// Asks the window to take or give back the keyboard.
    public Action RequestKeyboard { get; set; } = () => { };
    public Action ReleaseKeyboard { get; set; } = () => { };
    public Func<bool> HasKeyboard { get; set; } = () => false;
    /// Raised when the pointer poll may be needed again (something was opened or revealed).
    public event Action? Watch;

    public bool IsOpen => _open != Opened.None;
    public bool Revealed => _revealed;
    public bool Hovering => _hover;
    public WindowMode Mode => _mode;

    // ---------- inputs ----------

    public void SetMode(WindowMode mode)
    {
        if (mode == WindowMode.FullScreen) Below?.Invoke(null);
        if (_mode == mode) return;
        _mode = mode;
        if (mode == WindowMode.FullScreen) Close();
        if (mode != WindowMode.Maximised) { _revealed = false; _peeking = false; _peekTimer.Stop(); }
        Update();
    }

    public void SetPages(IReadOnlyList<PanelPage> pages)
    {
        _pages = pages;
        _surface.SetPages(pages);
        if (_open == Opened.Panel && !pages.Any(p => p.Id == _pageId)) _pageId = pages.FirstOrDefault()?.Id;
        Update();
    }

    public void SetIndicator(string key, Color? colour)
    {
        if (colour is { } c) _indicators[key] = c;
        else if (!_indicators.Remove(key)) return;
        _surface.SetIndicators(_indicators);
    }

    public void SetMark(string key, IslandMark? mark)
    {
        if (mark != null) _marks[key] = mark;
        else if (!_marks.Remove(key)) return;
        _surface.SetMarks(_marks);
    }

    SideNote? _beside, _later;
    DateTime _besideUntil;
    TimeSpan _laterFor;

    /// The capsule takes turns. A level (volume, brightness) shows at once; a name it interrupts comes back for the
    /// rest of its time. Names are kept quiet while alerts are paused.
    public void ShowBeside(SideNote? note)
    {
        if (note is { Text: not null } && _manager.AlertsPaused) return;
        if (note is { Text: null } && Below != null) { Level(note); return; }
        var now = DateTime.UtcNow;
        if (note is { Text: null } && _beside is { Text: not null } && _besideUntil - now > TimeSpan.FromSeconds(0.5))
        {
            _later = _beside;
            _laterFor = _besideUntil - now;
        }
        else if (note == null || note.Text != null) _later = null;
        Beside(note, TimeSpan.FromSeconds(note?.Text == null ? 1.5 : 4));
    }

    /// Where levels (volume, brightness) are shown instead of beside the island; null: beside it.
    public Action<SideNote?>? Below;

    System.Windows.Threading.DispatcherTimer? _levelAway;

    /// The bar above the taskbar has its own time and leaves whatever stands beside the island alone.
    void Level(SideNote note)
    {
        if (_levelAway == null)
        {
            _levelAway = new() { Interval = TimeSpan.FromSeconds(1.5) };
            _levelAway.Tick += (_, _) => { _levelAway.Stop(); Below?.Invoke(null); };
        }
        _levelAway.Stop();
        // nothing of ShourZnotch's stands over a film or a game
        if (_mode == WindowMode.FullScreen) { Below!(null); return; }
        Below!(note);
        _levelAway.Start();
    }

    void Beside(SideNote? note, TimeSpan shown)
    {
        _besideAway.Stop();
        _beside = note;
        _surface.SetBeside(note);
        if (note == null) return;
        _besideUntil = DateTime.UtcNow + shown;
        _besideAway.Interval = shown;
        _besideAway.Start();
    }

    void AfterBeside()
    {
        var next = _manager.AlertsPaused ? null : _later;          // names are kept quiet while paused
        _later = null;
        Beside(next, _laterFor);
    }

    public void Open(LiveActivity activity) => ExpandFocus(activity);

    /// The pointer is on a mark that takes a click: the island must not open from under it.
    public void PointerOnMark(bool on)
    {
        if (_onMark == on) return;
        _onMark = on;
        _hoverTimer.Stop();
        ArmHover();
    }

    /// A click on a mark is not a click on the island, and like one it must not be followed by the island
    /// opening under the pointer: the mark is often gone as soon as it has done its job.
    public void ClickMark(Action clicked)
    {
        _noHoverExpand = true;
        _hoverTimer.Stop();
        Log.Try("mark", clicked);
    }

    void Peek()
    {
        if (_mode != WindowMode.Maximised) return;
        _peeking = true;
        _peekTimer.Stop(); _peekTimer.Start();
        Update();
    }

    /// The pointer is on the island (or on one of its circles).
    public void PointerOver(LiveActivity? circle)
    {
        _entered = true;
        if (_hover && _circle == circle) return;
        _hover = true;
        _circle = circle;
        Update();
    }

    /// Called while the pointer is inside the keep-open zone but not necessarily on the shape.
    public void PointerStillNear(LiveActivity? circle)
    {
        _entered = true;
        if (_hover && _circle != circle) { _circle = circle; Update(); }
    }

    /// The pointer has been outside the keep-open zone for this long. Returns false when there is nothing left to watch.
    public bool PointerAway(TimeSpan time)
    {
        bool changed = false;
        if (_hover) { _hover = false; _circle = null; changed = true; }
        _noHoverExpand = false;
        _onMark = false;
        double ms = time.TotalMilliseconds;
        if (_revealed && ms >= 600) { _revealed = false; changed = true; }
        if (_holds == 0 && _entered)
        {
            if (_open == Opened.Expanded && ms >= 500) { Close(); changed = true; }
            else if (_open == Opened.Panel && ms >= 1200 && !_pinned && !Typing) { Close(); changed = true; }
        }
        if (changed) Update();
        return _revealed || (_open != Opened.None && _entered);
    }

    /// The wait for hover-open starts again while the pointer is still travelling.
    public void PointerMoved(Point p)
    {
        if ((p - _restAt).Length <= 6) return;
        _restAt = p;
        _movedOn |= (p - _openedAt).Length > SamePlace;
        if (!_hoverTimer.IsEnabled)
        {
            if (_circle != null) ArmHover();      // it was judged "not moved yet", and now it has
            return;
        }
        _hoverTimer.Stop();
        _hoverTimer.Start();
    }

    /// circle: the small circle that is held down, when the press is on one and not on the body.
    public void SetPressed(bool pressed, LiveActivity? circle = null)
    {
        if (_pressed == pressed) return;
        _pressed = pressed;
        _pressCircle = pressed ? circle : null;
        _surface.SetCirclePressed(_pressCircle);
        Update();
    }

    bool Typing => HasKeyboard() && Keyboard.FocusedElement is TextBoxBase or PasswordBox;

    /// Another program came to the front: a click outside, as far as we can tell.
    public void OutsideActivity()
    {
        if (_open == Opened.None) return;
        ReleaseKeyboard();            // someone else has it now; this never takes focus back from them
        if (_hover || _pinned || _holds > 0) return;
        Collapse();
    }

    // ---------- gestures ----------

    LiveActivity? Attached => ActivityManager.Arrange(_manager.Active, _focus).Centre;

    /// Opens one circle's activity for as long as the island stays expanded; the ranking is not changed.
    void ExpandFocus(LiveActivity circle)
    {
        if (_mode == WindowMode.FullScreen) return;
        _focus = circle;
        _circle = null;
        Expand();
    }

    /// at: where on the surface, when the click came from the pointer.
    public void Click(LiveActivity? circle, Point? at = null)
    {
        _noHoverExpand = true;
        _hoverTimer.Stop();
        if (circle != null)
        {
            ExpandFocus(circle);        // a circle always opens its own card
            return;
        }
        switch (State)
        {
            case IslandState.Line:
                _noHoverExpand = false;
                Reveal();
                break;
            case IslandState.Idle:
                OpenPanel();
                break;
            case IslandState.Compact:
                if (!_general.ClickOpensApp || !OpenOwner()) Expand();
                break;
            case IslandState.Expanded:
                if (ClickOpens(at) && OpenOwner()) Collapse();
                break;
            case IslandState.AlertWide or IslandState.AlertExpanded:
                _manager.DismissCurrent(true);
                break;
        }
    }

    bool ClickOpens(Point? at)
    {
        if (_general.ClickOpensApp || at is not { } p || Attached is not { } owner) return true;
        var card = _surface.TargetBounds;
        return owner.OpensAt(new Point(p.X - card.Left, p.Y - card.Top));
    }

    bool OpenOwner()
    {
        var owner = Attached;
        bool opened = false;
        if (owner != null) Log.Try($"open {owner.Id}", () => opened = owner.Open());
        return opened;
    }

    public void Hold(LiveActivity? circle)
    {
        _noHoverExpand = true;
        _hoverTimer.Stop();
        if (circle != null) { ExpandFocus(circle); return; }
        switch (State)
        {
            case IslandState.Line: Reveal(); if (Attached != null) Expand(); break;
            case IslandState.Idle: OpenPanel(); break;
            case IslandState.Compact: Expand(); break;
        }
    }

    void Reveal()
    {
        if (_mode != WindowMode.Maximised) return;
        _revealed = true;
        Update();
        Watch?.Invoke();
    }

    /// One step per 180 ms for anything that changes page, track or activity.
    bool Throttled()
    {
        long now = Environment.TickCount64;
        if (now - _lastStep < 180) return true;
        _lastStep = now;
        return false;
    }

    /// steps: whole wheel notches. Positive = up (vertical) or right (sideways).
    public void Wheel(int steps, bool horizontal, bool overHeader)
    {
        if (steps == 0) return;
        int sign = Math.Sign(steps);
        bool down = !horizontal && sign < 0, up = !horizontal && sign > 0;

        if (State is IslandState.Compact or IslandState.Expanded && Attached is { } activity)
        {
            if (horizontal && Throttled()) return;
            bool handled = false;
            var state = State;
            Log.Try($"wheel {activity.Id}", () => handled = activity.OnWheel(sign * 120, horizontal, state));
            if (handled) return;
            if (horizontal) { _manager.Cycle(sign); return; }
        }

        switch (State)
        {
            case IslandState.Line when down: Reveal(); break;
            case IslandState.Idle or IslandState.Compact when down && !Throttled(): OpenPanel(); break;
            case IslandState.Expanded when down && !Throttled(): OpenPanel(); break;
            case IslandState.Expanded when up && !Throttled(): Collapse(); break;
            case IslandState.Panel when horizontal && !Throttled(): CyclePage(sign); break;
            case IslandState.Panel when overHeader && !Throttled(): CyclePage(-sign); break;
            case IslandState.AlertWide or IslandState.AlertExpanded when up: _manager.DismissCurrent(false); break;
        }
    }

    public void Swipe(SwipeDirection direction)
    {
        _hoverTimer.Stop();
        _noHoverExpand = true;
        switch (direction)
        {
            case SwipeDirection.Up:
                if (State is IslandState.Expanded or IslandState.Panel) Collapse();
                else if (State is IslandState.AlertWide or IslandState.AlertExpanded) _manager.DismissCurrent(false);
                break;
            case SwipeDirection.Down:
                if (State == IslandState.Compact) Expand();
                else if (State is IslandState.Idle or IslandState.Expanded) OpenPanel();
                break;
            default:
                if (State is IslandState.Compact or IslandState.Expanded) _manager.Cycle(direction == SwipeDirection.Left ? 1 : -1);
                break;
        }
    }

    /// Right-click. Returns true if it was used up (an alert is dismissed); otherwise show the menu.
    public bool RightClick()
    {
        if (State is not (IslandState.AlertWide or IslandState.AlertExpanded)) return false;
        _manager.DismissCurrent(false);
        return true;
    }


    /// A click that was plainly meant for something else. Pinned stays, and so does a card a menu or a drag is holding.
    public void ClickedOutside()
    {
        if (_open == Opened.None || _pinned || _holds > 0) return;
        ReleaseKeyboard();
        Collapse();
    }

    public void Escape()
    {
        _noHoverExpand = true;
        Collapse();
    }

    // ---------- open and close ----------

    public void Expand()
    {
        if (_mode == WindowMode.FullScreen || Attached == null) return;
        _open = Opened.Expanded;
        _openedAt = _restAt;
        _movedOn = false;
        _entered = _hover;
        Update();
        Watch?.Invoke();
    }

    public void Collapse()
    {
        Close();
        Update();
    }

    void Close()
    {
        bool was = _open != Opened.None;
        _open = Opened.None;
        _focus = null;
        _pinned = false;
        _entered = false;
        _surface.Panel.Pinned = false;
        if (was) ReleaseKeyboard();
    }

    public IDisposable HoldOpen()
    {
        _holds++;
        return new Token(() => { if (--_holds == 0) Watch?.Invoke(); });
    }

    public void TogglePanel()
    {
        if (_open == Opened.Panel) Collapse();
        else { OpenPanel(); if (_open == Opened.Panel) { RequestKeyboard(); FocusPage(); } }
    }

    public void OpenPanel(string? pageId = null)
    {
        if (_mode == WindowMode.FullScreen) return;
        var id = pageId ?? _general.LastPage;
        var page = _pages.FirstOrDefault(p => p.Id == id) ?? _pages.FirstOrDefault();
        bool already = _open == Opened.Panel;
        _open = Opened.Panel;
        _pageId = page?.Id;
        if (!already) _entered = _hover;
        Remember(page);
        Update();
        Watch?.Invoke();
        if (page is { NeedsKeyboard: true }) { RequestKeyboard(); FocusPage(); }
    }

    /// The wheel over the body of the panel: turns the page, and leaves the keyboard where it is.
    public void TurnPage(int steps)
    {
        if (steps != 0 && State == IslandState.Panel && !Throttled()) CyclePage(-Math.Sign(steps), keyboard: false);
    }

    void SelectPage(string id) => SelectPage(id, true);

    void SelectPage(string id, bool keyboard)
    {
        var page = _pages.FirstOrDefault(p => p.Id == id);
        if (page == null || _open != Opened.Panel) return;
        _pageId = id;
        Remember(page);
        Update();
        if (keyboard && page.NeedsKeyboard) { RequestKeyboard(); FocusPage(); }
    }

    void CyclePage(int direction, bool keyboard = true)
    {
        if (_pages.Count < 2) return;
        int at = 0;
        for (int i = 0; i < _pages.Count; i++) if (_pages[i].Id == _pageId) at = i;
        int next = Math.Clamp(at + direction, 0, _pages.Count - 1);
        if (next != at) SelectPage(_pages[next].Id, keyboard);
    }

    void Remember(PanelPage? page)
    {
        if (page == null || _general.LastPage == page.Id) return;
        _general.LastPage = page.Id;
        _store.Save(GeneralSettings.Section);
    }

    void FocusPage() => _dispatcher.InvokeAsync(() =>
    {
        if (_open != Opened.Panel) return;
        var view = _surface.Panel.CurrentPage;
        view?.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }, DispatcherPriority.Loaded);

    // ---------- state ----------

    void OnHoverTimer()
    {
        _hoverTimer.Stop();
        if (!_hover || _pressed) return;
        if (MouseHeld()) { _hoverTimer.Start(); return; }
        if (_circle is { } circle)
        {
            // resting on a small circle opens that activity while the pointer stays (music, Claude, downloads)
            if (!CircleOpens()) return;
            // a card just opened moves the circles: one that slid under a still pointer must not swap the cards back
            if (State == IslandState.Expanded && !_movedOn) return;
            ExpandFocus(circle);
            return;
        }
        if (State == IslandState.Line) Reveal();
        else if (State == IslandState.Compact && _general.HoverExpands && !_noHoverExpand && !_onMark) Expand();
    }

    /// From the closed island, beside a card that keeps its circles, and from one open card to another.
    bool CircleOpens() => _general.HoverExpands && State switch
    {
        IslandState.Compact or IslandState.Idle => !_noHoverExpand,
        IslandState.AlertExpanded => !_noHoverExpand && _manager.CurrentAlert?.KeepCircles == true,
        IslandState.Expanded => _circle != _focus,
        _ => false,
    };

    void ArmHover()
    {
        int wait = !_hover || _pressed ? 0
            : _circle != null ? (CircleOpens() ? 300 : 0)
            : State == IslandState.Line ? 180
            : State == IslandState.Compact && _general.HoverExpands && !_noHoverExpand && !_onMark ? 300 : 0;
        if (wait == 0) { _hoverTimer.Stop(); return; }
        var interval = TimeSpan.FromMilliseconds(wait);
        if (_hoverTimer.IsEnabled && _hoverTimer.Interval == interval) return;
        _hoverTimer.Stop();
        _hoverTimer.Interval = interval;
        _hoverTimer.Start();
    }

    IslandState Choose(LiveActivity? attached, IslandAlert? alert)
    {
        if (_mode == WindowMode.FullScreen) return IslandState.Hidden;
        IslandState? alertState = alert == null ? null : alert.Shape == AlertShape.Expanded ? IslandState.AlertExpanded : IslandState.AlertWide;
        if (alert is { Priority: >= 100 }) return alertState!.Value;
        if (_open == Opened.Panel) return IslandState.Panel;
        if (_open == Opened.Expanded && attached != null) return IslandState.Expanded;
        if (alertState is { } a) return a;

        var resting = attached != null ? IslandState.Compact : IslandState.Idle;
        if (_mode != WindowMode.Maximised || _general.OverMaximised == GeneralSettings.OverStay) return resting;
        if (_revealed || _peeking) return resting;
        if (_general.OverMaximised != GeneralSettings.OverLine && attached is { Unobtrusive: false }) return IslandState.Compact;
        return IslandState.Line;
    }

    public void Update()
    {
        if (_updating) { _again = true; return; }
        _updating = true;
        try
        {
            do
            {
                _again = false;
                _manager.SetSituation(_mode == WindowMode.FullScreen, _open != Opened.None,
                    _mode == WindowMode.Maximised && !_general.AlertsOverMaximised);
                Apply();
            }
            while (_again);
        }
        finally { _updating = false; }
    }

    void Apply()
    {
        var active = _manager.Active;
        if (_focus != null && !_focus.IsActive) _focus = null;
        var (attached, left, right) = ActivityManager.Arrange(active, _focus);
        var outer = active.FirstOrDefault(a => a.Side == CircleSide.Outer && a != attached);
        if (_open == Opened.Expanded && attached == null) Close();
        var alert = _manager.CurrentAlert;
        var state = Choose(attached, alert);
        var page = state == IslandState.Panel ? _pages.FirstOrDefault(p => p.Id == _pageId) : null;

        _surface.Apply(new SurfaceState
        {
            State = state,
            Look = _general.Look,
            Attached = attached,
            Right = right,
            Left = left,
            Outer = outer,
            Alert = state is IslandState.AlertWide or IslandState.AlertExpanded ? alert : null,
            Page = page,
            LineColour = attached != null ? Color.FromArgb(0xB3, attached.Tint.R, attached.Tint.G, attached.Tint.B) : null,
        });

        bool changed = state != State;
        State = state;

        double swell = 1;
        if (_pressed && _circle == null && _pressCircle == null && state is IslandState.Idle or IslandState.Compact or IslandState.Expanded) swell = 0.96;
        else if (_hover && _circle == null)
            swell = state is IslandState.Idle or IslandState.Compact ? 1.03 : state == IslandState.Expanded ? 1.01 : 1;
        _surface.SetSwell(swell);
        _surface.SetCircleHover(_hover ? _circle : null);
        Decor.SetHover(_hover || _open != Opened.None);
        _manager.SetHover(_hover && state is IslandState.AlertWide or IslandState.AlertExpanded);
        ArmHover();

        if (attached != null && _preloaded.Add(attached))
            _dispatcher.InvokeAsync(() => _surface.Preload(attached), DispatcherPriority.ApplicationIdle);

        if (changed) Log.Try("state changed handler", () => StateChanged?.Invoke(this, EventArgs.Empty));
    }

    sealed class Token(Action release) : IDisposable
    {
        Action? _release = release;
        public void Dispose() { _release?.Invoke(); _release = null; }
    }
}
