using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using ShourZnotch.Core;

namespace ShourZnotch.Features.Calendar;

/// Today's date in a circle of its own, left of the left circle, with the month one hover away.
public sealed class CalendarFeature : IslandFeature
{
    FeatureContext? _ctx;
    DispatcherTimer? _timer;
    ClockHandlers? _handlers;

    // test seams
    internal Func<DateTime> Now = () => DateTime.Now;
    internal Func<CultureInfo> Culture = FreshCulture;
    internal CalendarActivity? Activity;
    /// How long the timer is set for, or null while it is not running.
    internal TimeSpan? NextCheck => _timer is { IsEnabled: true } t ? t.Interval : null;

    public override string Id => "calendar";
    public override string Name => "Calendar";
    public override string Description => "Today's date in a circle on the left, with the month one hover away.";
    public override int Order => 92;

    sealed record ClockHandlers(EventHandler Time, PowerModeChangedEventHandler Power, SessionSwitchEventHandler Session, UserPreferenceChangedEventHandler Preference);

    public override void Start(FeatureContext context)
    {
        _ctx = context;
        Activity = new CalendarActivity(Now(), Culture(), Refresh);
        context.Activities.Register(Activity);
        _timer = new DispatcherTimer(DispatcherPriority.Normal, context.Dispatcher);
        _timer.Tick += (_, _) => Log.Try("calendar", Refresh);
        // modern standby may not report a resume, so an unlock counts too
        _handlers = new ClockHandlers(
            (_, _) => context.Ui(Refresh),
            (_, e) => { if (e.Mode == PowerModes.Resume) context.Ui(Refresh); },
            (_, e) => { if (e.Reason == SessionSwitchReason.SessionUnlock) context.Ui(Refresh); },
            (_, e) => { if (e.Category == UserPreferenceCategory.Locale) context.Ui(Refresh); });
        SystemEvents.TimeChanged += _handlers.Time;
        SystemEvents.PowerModeChanged += _handlers.Power;
        SystemEvents.SessionSwitch += _handlers.Session;
        SystemEvents.UserPreferenceChanged += _handlers.Preference;
        Refresh();
    }

    public override void Stop()
    {
        if (_handlers != null)
        {
            SystemEvents.TimeChanged -= _handlers.Time;
            SystemEvents.PowerModeChanged -= _handlers.Power;
            SystemEvents.SessionSwitch -= _handlers.Session;
            SystemEvents.UserPreferenceChanged -= _handlers.Preference;
            _handlers = null;
        }
        _timer?.Stop(); _timer = null;
        if (Activity != null) _ctx?.Activities.Unregister(Activity);
        Activity = null;
        _ctx = null;
    }

    /// Shows today and sleeps until tomorrow. If the timer fires early it simply sets itself again.
    internal void Refresh()
    {
        if (_ctx == null || Activity == null || _timer == null) return;
        TimeZoneInfo.ClearCachedData();
        var now = Now();
        Activity.Show(now, Culture());
        _timer.Stop();
        _timer.Interval = MonthLayout.UntilTomorrow(now);
        _timer.Start();
    }

    /// Carries the user's own first day of the week, also after they change it.
    static CultureInfo FreshCulture()
    {
        CultureInfo.CurrentCulture.ClearCachedData();
        return new CultureInfo(CultureInfo.CurrentCulture.Name);
    }

    public override IEnumerable<DemoScene> GetDemoScenes()
    {
        var culture = new CultureInfo("en-US", false);
        CalendarActivity On(int year, int month, int day) => new(new DateTime(year, month, day), culture);
        yield return new DemoScene { Name = "calendar-circle-idle", State = IslandState.Idle, Outer = On(2026, 2, 4) };
        yield return new DemoScene { Name = "calendar-circle-two-digits", State = IslandState.Idle, Outer = On(2026, 9, 30) };
        yield return new DemoScene { Name = "calendar-circle-music", State = IslandState.Compact, Attached = new SampleMusic(), Outer = On(2026, 2, 4), Right = new SampleAgent(), MorphFrom = IslandState.Idle };
        yield return new DemoScene { Name = "calendar-circle-downloads", State = IslandState.Idle, Outer = On(2026, 2, 4), Left = new SampleDownloads() };
        yield return new DemoScene { Name = "calendar-circle-all", State = IslandState.Compact, Attached = new SampleMusic(), Outer = On(2026, 2, 4), Left = new SampleDownloads(), Right = new SampleAgent(), MorphFrom = IslandState.Idle };
        yield return new DemoScene { Name = "calendar-card", State = IslandState.Expanded, Attached = On(2026, 12, 23), MorphFrom = IslandState.Idle };
        yield return new DemoScene { Name = "calendar-card-six-rows", State = IslandState.Expanded, Attached = On(2026, 8, 31) };
        yield return new DemoScene { Name = "calendar-card-four-rows", State = IslandState.Expanded, Attached = On(2026, 2, 4) };
        var browsed = On(2026, 12, 23);
        browsed.Browse(1);
        yield return new DemoScene { Name = "calendar-card-browsed", State = IslandState.Expanded, Attached = browsed };
    }
}

sealed class CalendarActivity : LiveActivity
{
    readonly Action? _shown;
    readonly List<Action> _views = new();

    /// shown: the card has just been opened.
    public CalendarActivity(DateTime today, CultureInfo culture, Action? shown = null) : base("calendar", "Calendar", 15)
    {
        Today = today.Date;
        Culture = culture;
        _shown = shown;
        Tint = Theme.Red;
        IsActive = true;
    }

    public DateTime Today { get; private set; }
    public CultureInfo Culture { get; private set; }
    /// Months from the current one, for the card.
    public int Offset { get; private set; }

    public override CircleSide Side => CircleSide.Outer;
    public override bool CircleOnly => true;
    public override Size ExpandedSize => new(371, 196);

    public void Show(DateTime today, CultureInfo culture)
    {
        // CultureInfo.Equals ignores the first day of the week, so these are compared one by one
        if (today.Date == Today && culture.Name == Culture.Name && culture.DateTimeFormat.FirstDayOfWeek == Culture.DateTimeFormat.FirstDayOfWeek) return;
        Today = today.Date;
        Culture = culture;
        Offset = 0;
        foreach (var update in _views) update();
    }

    public void Browse(int offset)
    {
        offset = Math.Clamp(offset, -1200, 1200);
        if (offset == Offset) return;
        Offset = offset;
        foreach (var update in _views) update();
    }

    /// Down or right = the next month.
    public override bool OnWheel(int delta, bool horizontal, IslandState state)
    {
        if (state != IslandState.Expanded) return false;
        Browse(Offset + (horizontal ? Math.Sign(delta) : -Math.Sign(delta)));
        return true;
    }

    public override FrameworkElement CreateView(ViewSlot slot)
    {
        if (slot == ViewSlot.Trailing) return new Border();
        if (slot == ViewSlot.Expanded)
        {
            var view = new CalendarView();
            void Update() => view.Set(Today, Culture, Offset);
            _views.Add(Update);
            Update();
            view.Loaded += (_, _) => { Browse(0); _shown?.Invoke(); };
            return view;
        }
        var icon = new DateIcon();
        void Redraw() => icon.Set(Today, Culture);
        _views.Add(Redraw);
        Redraw();
        return icon;
    }
}
