using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using ShourZnotch.Features.Calendar;

namespace ShourZnotch.Core;

static partial class LogicMain
{
    static void CalendarTests()
    {
        string Grid(int year, int month, DayOfWeek first)
        {
            var m = MonthLayout.Of(year, month, first);
            return $"{m.Lead} {m.Days} {m.Rows}";
        }
        Check("Feb 2026 from Sunday: four rows", Grid(2026, 2, DayOfWeek.Sunday), "0 28 4");
        Check("Feb 2026 from Monday", Grid(2026, 2, DayOfWeek.Monday), "6 28 5");
        Check("Jun 2026 from Monday", Grid(2026, 6, DayOfWeek.Monday), "0 30 5");
        Check("Aug 2026 from Sunday: six rows", Grid(2026, 8, DayOfWeek.Sunday), "6 31 6");
        Check("Aug 2026 from Monday", Grid(2026, 8, DayOfWeek.Monday), "5 31 6");
        Check("May 2026 from Saturday", Grid(2026, 5, DayOfWeek.Saturday), "6 31 6");
        Check("Feb 2028, a leap year", Grid(2028, 2, DayOfWeek.Sunday), "2 29 5");
        var august = MonthLayout.Of(2026, 8, DayOfWeek.Sunday);
        Check("first and last cell", (august.Cell(1), august.Cell(31)), ((0, 6), (5, 1)));
        Check("wakes just after midnight", MonthLayout.UntilTomorrow(new DateTime(2026, 6, 10, 23, 59, 59)).TotalSeconds, 1.05);

        CultureInfo From(DayOfWeek first)
        {
            var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            culture.DateTimeFormat.FirstDayOfWeek = first;
            return culture;
        }
        var day = new DateTime(2026, 8, 5);
        var activity = new CalendarActivity(day, From(DayOfWeek.Monday));
        var view = (CalendarView)activity.CreateView(ViewSlot.Expanded);
        Check("week starts where the user's does", view.Month.Layout.Lead, 5);
        activity.Show(day, From(DayOfWeek.Sunday));
        Check("and follows a change of that alone", view.Month.Layout.Lead, 6);
        activity.Browse(-1);
        Check("browsing shows another month, today not circled", (view.Month.Title, view.Month.TodayCell), ("July 2026", (int?)null));
        activity.Browse(0);
        Check("and back", (view.Month.Title, view.Month.TodayCell), ("August 2026", (int?)5));
        activity.Browse(2);
        view.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        Check("opening the card again starts at this month", activity.Offset, 0);

        // the feature follows the date
        var manager = new ActivityManager(Dispatcher.CurrentDispatcher);
        var context = new FeatureContext
        {
            Activities = manager, Island = null!, Foreground = new Front(), Settings = new SettingsStore(System.IO.Path.GetTempPath(), inMemory: true),
            Services = new ServiceHub(), Dispatcher = Dispatcher.CurrentDispatcher, Log = _ => { },
        };
        var feature = new CalendarFeature();
        var real = DateTime.Now;
        var start = new DateTime(2026, 12, 31, 23, 59, 59, 700);
        feature.Now = () => start + (DateTime.Now - real);
        feature.Start(context);
        try
        {
            Pump(800);
            Check("midnight turns the page", feature.Activity!.Today, new DateTime(2027, 1, 1));
            Check("and it sleeps until the next one", feature.NextCheck?.TotalHours > 23, true);
            start = start.AddDays(3); feature.Refresh();
            Check("clock set forward", feature.Activity.Today, new DateTime(2027, 1, 4));
            start = start.AddDays(-1); feature.Refresh();
            Check("clock set back", feature.Activity.Today, new DateTime(2027, 1, 3));
        }
        finally { feature.Stop(); }
        Check("circle goes with the calendar", (manager.Active.Count, feature.NextCheck), (0, (TimeSpan?)null));
        feature.Refresh();
        feature.Start(context);
        Check("and comes back", manager.Active.Count, 1);
        feature.Stop();

        foreach (var look in new[] { IslandLook.Pill, IslandLook.Notch }) OuterCircleTests(look);
    }

    /// The third circle on a real surface: where it is, what it opens, and that the opened card stays open.
    static void OuterCircleTests(IslandLook look)
    {
        var store = new SettingsStore(System.IO.Path.GetTempPath(), inMemory: true);
        store.Get<GeneralSettings>(GeneralSettings.Section).Look = look;
        var manager = new ActivityManager(Dispatcher.CurrentDispatcher);
        var surface = new IslandSurface();
        var c = new IslandController(surface, manager, store, Dispatcher.CurrentDispatcher);
        var calendar = new CalendarActivity(new DateTime(2026, 12, 23), CultureInfo.InvariantCulture);
        var downloads = new Act("downloads", 20) { Prefers = CircleSide.Left, Satellite = true };
        var music = new Act("music", 60);
        manager.Register(calendar); manager.Register(downloads); manager.Register(music);
        c.Update(); surface.Settle();

        double d = look == IslandLook.Pill ? Metrics.DetachedSize : Metrics.DetachedSizeNotch;
        double y = (look == IslandLook.Pill ? Metrics.PillTop : Metrics.DetachedTopNotch) + d / 2;
        Point Circle(int place) => new(Metrics.WindowWidth / 2 - surface.BodyWidth / 2 - Metrics.DetachedGap - d / 2 - place * (d + Metrics.DetachedGap), y);
        string At(Point p) => surface.Circles.Hit(p)?.Id ?? "-";

        Check($"{look}: alone, the island stays idle", c.State, IslandState.Idle);
        Check($"{look}: with no left circle it takes that place", (At(Circle(0)), At(Circle(1))), ("calendar", "-"));
        c.SetMode(WindowMode.Maximised); surface.Settle();
        Check($"{look}: alone over maximised, the thin line", c.State, IslandState.Line);
        c.SetMode(WindowMode.Normal);

        downloads.On(true); surface.Settle();
        Check($"{look}: beside downloads it moves one further out", (At(Circle(0)), At(Circle(1))), ("downloads", "calendar"));
        music.On(true); surface.Settle();
        Check($"{look}: and with music", (At(Circle(0)), At(Circle(1))), ("downloads", "calendar"));

        var centre = Circle(1);
        var edge = new Point(centre.X - d / 2 + 1, centre.Y);
        c.PointerOver(calendar); Pump(360); surface.Settle();
        Check($"{look}: resting on it opens the month", c.State == IslandState.Expanded && surface.Attached == calendar, true);
        Check($"{look}: the card stays open under the resting pointer", (surface.OnWayFromOuter(centre), surface.OnWayFromOuter(edge)), (true, true));
        Check($"{look}: but not from far away", surface.OnWayFromOuter(new Point(edge.X - 30, y)), false);
        c.Wheel(-1, false, false);
        Check($"{look}: wheel down, next month", (calendar.Offset, c.State), (1, IslandState.Expanded));
        c.Escape(); surface.Settle();
        Check($"{look}: closed, the way is gone", (c.State, surface.OnWayFromOuter(centre)), (IslandState.Compact, false));
        c.PointerAway(TimeSpan.FromSeconds(3));     // the hover flag behind the decorations is shared by all tests

        // from the downloads card straight on to the calendar
        surface.Settle();
        var rest = Circle(0);      // the circles move when a card opens
        c.PointerOver(downloads); c.PointerMoved(rest); Pump(360); surface.Settle();
        Check($"{look}: resting on downloads opens it", surface.Attached == downloads, true);
        c.PointerOver(calendar); c.PointerMoved(rest - new Vector(10, 0)); Pump(360); surface.Settle();
        Check($"{look}: a circle sliding under a still pointer does not swap cards", surface.Attached == downloads, true);
        c.PointerOver(null); c.PointerOver(calendar); c.PointerMoved(rest - new Vector(120, 0)); Pump(360); surface.Settle();
        Check($"{look}: moving on to the calendar opens it", (c.State, surface.Attached == calendar), (IslandState.Expanded, true));
        // and back: the downloads circle now stands where the calendar one did, so a small move on it is enough
        var spot = Circle(0);
        c.PointerOver(null); c.PointerOver(downloads); c.PointerMoved(spot); Pump(360); surface.Settle();
        Check($"{look}: and back from the calendar to downloads", surface.Attached == downloads, true);
        spot = Circle(1);
        c.PointerOver(null); c.PointerOver(calendar); c.PointerMoved(spot); Pump(360); surface.Settle();
        Check($"{look}: and to the calendar once more", surface.Attached == calendar, true);

        // back again from a spot close to where the last card was opened, after having left it
        var near = Circle(0);
        c.PointerOver(null); c.PointerMoved(near - new Vector(200, 0)); c.PointerOver(downloads); c.PointerMoved(near); Pump(360); surface.Settle();
        c.PointerOver(null); c.PointerMoved(near - new Vector(200, 0));
        c.PointerOver(calendar); c.PointerMoved(Circle(1)); Pump(360); surface.Settle();
        Check($"{look}: a second round trip still works", surface.Attached == calendar, true);

        c.ClickedOutside(); surface.Settle();
        Check($"{look}: a click elsewhere closes the card", (c.IsOpen, c.State), (false, IslandState.Compact));
        c.OpenPanel(); surface.Settle(); c.ClickedOutside(); surface.Settle();
        Check($"{look}: and the panel", c.IsOpen, false);
        var outside = new OutsideClick();
        var p = new Point(900, 600);
        Check($"{look}: a click outside counts, a drag or a drop does not",
            (!outside.Button(true, true, p) && outside.Button(false, true, p),
             outside.Button(true, true, p) || outside.Button(false, true, p + new Vector(80, 0)),
             outside.Button(true, true, p) || outside.Button(false, false, p)), (true, false, false));
        c.Escape(); c.PointerAway(TimeSpan.FromSeconds(3));
    }
}
