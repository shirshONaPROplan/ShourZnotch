using System.Diagnostics;
using System.Windows.Threading;

namespace ShourZnotch.Core;

/// Activities (who is attached, who sits in the circles) and the alert queue. All state lives on the UI thread.
sealed class ActivityManager : IActivityManager
{
    sealed class Entry
    {
        public required IslandAlert Alert;
        public long Seq;
        public DateTime Arrived;
    }

    static readonly TimeSpan MaxWait = TimeSpan.FromMinutes(5);
    const int MaxQueue = 5;
    /// From this priority up (waiting Claude, critical memory) an earlier tap on a circle no longer holds the middle.
    public const int Urgent = 85;

    /// Who goes where. ranked: active activities, best first. focus: one being looked at just now (its circle was
    /// opened), which takes the middle without changing the ranking. The two best of the rest get the circles, on
    /// their preferred side; anything beyond that stays hidden until there is room again. Outer activities have their
    /// own circle, so they are never picked for these two. A circle-only left activity (downloads) has nowhere else
    /// to be seen, so the left circle is kept for it.
    public static (LiveActivity? Centre, LiveActivity? Left, LiveActivity? Right) Arrange(IReadOnlyList<LiveActivity> ranked, LiveActivity? focus = null)
    {
        var centre = focus != null && ranked.Contains(focus) ? focus : ranked.FirstOrDefault(a => !a.CircleOnly && a.Side != CircleSide.None);
        LiveActivity? left = ranked.FirstOrDefault(a => a != centre && a is { CircleOnly: true, Side: CircleSide.Left });
        LiveActivity? right = ranked.FirstOrDefault(a => a != centre && a is { Insists: true, Side: CircleSide.Right });
        var others = ranked.Where(a => a != centre && a != left && a != right && a.Side is not (CircleSide.Outer or CircleSide.None))
            .Take(2 - (left == null ? 0 : 1) - (right == null ? 0 : 1)).ToList();
        var rest = new List<LiveActivity>();
        foreach (var a in others)
        {
            if (a.Side == CircleSide.Left && left == null) left = a;
            else if (a.Side == CircleSide.Right && right == null) right = a;
            else rest.Add(a);
        }
        foreach (var a in rest)
            if (right == null) right = a;
            else left ??= a;
        return (centre, left, right);
    }

    readonly Dispatcher _dispatcher;
    readonly List<LiveActivity> _registered = new();
    readonly Dictionary<LiveActivity, long> _since = new();
    readonly List<LiveActivity> _active = new();
    readonly List<Entry> _queue = new();
    readonly DispatcherTimer _alertTimer;
    readonly Stopwatch _shown = new();
    LiveActivity? _promoted;
    Entry? _current;
    long _seq;
    bool _fullScreen, _userOpen, _blockedByMaximised, _hover;
    DateTime _pausedUntil;

    public ActivityManager(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _alertTimer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher);
        _alertTimer.Tick += (_, _) => Expire();
        _alertTimer.Stop();
    }

    /// Activities or the current alert changed.
    public event EventHandler? Changed;
    /// An activity became active or asked for a peek.
    public event Action<LiveActivity>? PeekWanted;
    public event Action<LiveActivity>? Removed;

    public IReadOnlyList<LiveActivity> Active => _active;
    public IslandAlert? CurrentAlert => _current?.Alert;
    public int CurrentAlertPriority => _current?.Alert.Priority ?? -1;
    public bool AlertsPaused => DateTime.UtcNow < _pausedUntil;

    void OnUi(Action action)
    {
        if (_dispatcher.CheckAccess()) action();
        else _dispatcher.InvokeAsync(() => Log.Try("activity manager", action));
    }

    // ---------- activities ----------

    public void Register(LiveActivity activity) => OnUi(() =>
    {
        if (_registered.Contains(activity)) return;
        _registered.Add(activity);
        activity.Changed += OnActivityChanged;
        activity.PeekRequested += OnPeekRequested;
        Track(activity);
    });

    public void Unregister(LiveActivity activity) => OnUi(() =>
    {
        if (!_registered.Remove(activity)) return;
        activity.Changed -= OnActivityChanged;
        activity.PeekRequested -= OnPeekRequested;
        _since.Remove(activity);
        if (_promoted == activity) _promoted = null;
        Sort();
        Changed?.Invoke(this, EventArgs.Empty);
        Removed?.Invoke(activity);
    });

    void OnActivityChanged(object? sender, EventArgs e) => OnUi(() => { if (sender is LiveActivity a && _registered.Contains(a)) Track(a); });

    void OnPeekRequested(object? sender, EventArgs e) => OnUi(() => { if (sender is LiveActivity a && a.IsActive) PeekWanted?.Invoke(a); });

    void Track(LiveActivity a)
    {
        bool started = false;
        if (a.IsActive) started = _since.TryAdd(a, ++_seq);
        else { _since.Remove(a); if (_promoted == a) _promoted = null; }
        Sort();
        if (started && !a.CircleOnly && a.Side != CircleSide.None) PeekWanted?.Invoke(a);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    int Rank(LiveActivity a, LiveActivity b)
    {
        int c = b.Priority.CompareTo(a.Priority);
        return c != 0 ? c : _since[b].CompareTo(_since[a]);
    }

    void Sort()
    {
        _active.Clear();
        foreach (var a in _registered) if (a.IsActive && _since.ContainsKey(a)) _active.Add(a);
        _active.Sort(Rank);
        if (_promoted == null) return;
        if (_active.Count > 0 && _active[0].Priority >= Urgent && _promoted.Priority < Urgent) return;
        if (_active.Remove(_promoted)) _active.Insert(0, _promoted);
    }

    public void Promote(LiveActivity activity) => OnUi(() =>
    {
        if (!activity.IsActive || !_registered.Contains(activity)) return;
        _promoted = activity;
        Sort();
        Changed?.Invoke(this, EventArgs.Empty);
    });

    /// Next (+1) or previous (-1) activity in the unpromoted order, wrapping round.
    public void Cycle(int direction)
    {
        var order = _active.Where(a => !a.CircleOnly && a.Side != CircleSide.None).ToList();
        if (order.Count < 2) return;
        var current = order[0];
        order.Sort(Rank);
        int at = order.IndexOf(current);
        Promote(order[((at + direction) % order.Count + order.Count) % order.Count]);
    }

    // ---------- alerts ----------

    /// Told by the controller where the island is, so that alerts wait or drop as DESIGN 4.8 says.
    public void SetSituation(bool fullScreen, bool userOpen, bool blockedByMaximised)
    {
        if (_fullScreen == fullScreen && _userOpen == userOpen && _blockedByMaximised == blockedByMaximised) return;
        _fullScreen = fullScreen; _userOpen = userOpen; _blockedByMaximised = blockedByMaximised;
        Pump();
    }

    /// The alert timer stops while the pointer rests on it.
    public void SetHover(bool hover)
    {
        if (_hover == hover) return;
        _hover = hover;
        Arm();
    }

    public void PauseAlerts(TimeSpan time)
    {
        _pausedUntil = time > TimeSpan.Zero ? DateTime.UtcNow + time : default;
        if (AlertsPaused) _queue.RemoveAll(e => e.Alert.Priority < 100);
        Pump();
    }

    bool Allowed(IslandAlert a) => a.Priority >= 100
        ? !_fullScreen
        : !_fullScreen && !_userOpen && !_blockedByMaximised && !AlertsPaused;

    public void Post(IslandAlert alert) => OnUi(() =>
    {
        int at = _queue.FindIndex(e => e.Alert.Key == alert.Key);
        if (at >= 0)
        {
            var old = _queue[at];
            if (ReferenceEquals(old.Alert, alert))
            {
                if (old == _current) { _shown.Reset(); Arm(); }
                Changed?.Invoke(this, EventArgs.Empty);
                return;
            }
            old.Alert = alert; old.Arrived = DateTime.UtcNow;
            if (old == _current)
            {
                _shown.Reset();
                if (!Allowed(alert)) _current = null;
                else { Arm(); Changed?.Invoke(this, EventArgs.Empty); return; }
                Pump(true);
                return;
            }
        }
        else
        {
            if (alert.Priority < 100 && AlertsPaused) return;
            if (alert.Priority < 50 && (_fullScreen || _userOpen || _blockedByMaximised)) return;
            _queue.Add(new Entry { Alert = alert, Seq = ++_seq, Arrived = DateTime.UtcNow });
            while (_queue.Count > MaxQueue)
            {
                var worst = _queue.Where(e => e != _current).OrderBy(e => e.Alert.Priority).ThenByDescending(e => e.Seq).First();
                _queue.Remove(worst);
            }
        }
        Pump();
    });

    public void Dismiss(string alertKey) => OnUi(() =>
    {
        var entry = _queue.Find(e => e.Alert.Key == alertKey);
        if (entry == null) return;
        _queue.Remove(entry);
        bool was = entry == _current;
        if (was) { _current = null; _shown.Reset(); }
        Pump(was);
    });

    /// The user clicked or swiped the alert away.
    public void DismissCurrent(bool clicked)
    {
        var entry = _current;
        if (entry == null) return;
        _queue.Remove(entry);
        _current = null; _shown.Reset(); _hover = false;
        Pump(true);
        var action = clicked && entry.Alert.Clicked != null ? entry.Alert.Clicked : entry.Alert.Dismissed;
        if (action != null) Log.Try($"alert {entry.Alert.Key}", action);
    }

    void Expire()
    {
        _alertTimer.Stop();
        if (_current != null) _queue.Remove(_current);
        _current = null; _shown.Reset();
        Pump(true);
    }

    void Pump(bool changed = false)
    {
        var now = DateTime.UtcNow;
        _queue.RemoveAll(e => e != _current && e.Alert.Priority < 100 && now - e.Arrived > MaxWait);
        var before = _current;
        if (_current != null && !Allowed(_current.Alert)) { _current = null; _shown.Reset(); }
        Entry? best = null;
        foreach (var e in _queue)
            if (Allowed(e.Alert) && (best == null || e.Alert.Priority > best.Alert.Priority || (e.Alert.Priority == best.Alert.Priority && e.Seq < best.Seq)))
                best = e;
        if (best != null && (_current == null || (best.Alert.Priority >= 100 && _current.Alert.Priority < 100)))
        {
            _current = best; _shown.Reset(); _hover = false;
        }
        Arm();
        if (changed || before != _current) Changed?.Invoke(this, EventArgs.Empty);
    }

    void Arm()
    {
        _alertTimer.Stop();
        if (_current == null) return;
        if (_hover) { _shown.Stop(); return; }
        _shown.Start();
        var limit = _current.Alert.Duration;
        var cut = TimeSpan.FromSeconds(1.5);
        if (_current.Alert.Priority < 100 && limit > cut && _queue.Any(e => e != _current && Allowed(e.Alert))) limit = cut;
        var left = limit - _shown.Elapsed;
        _alertTimer.Interval = left > TimeSpan.FromMilliseconds(15) ? left : TimeSpan.FromMilliseconds(15);
        _alertTimer.Start();
    }
}
