using System.Windows;
using System.Windows.Threading;
using System.Text;
namespace ShourZnotch.Core;

sealed class Act : LiveActivity
{
    public bool Opens;
    public int Opened;
    public CircleSide Prefers;
    public bool Satellite, Keeps;
    public override bool ShowsTime => Keeps;
    public override CircleSide Side => Prefers;
    public override bool CircleOnly => Satellite;
    public Act(string id, int priority) : base(id, id, priority) { }
    public void On(bool v) => IsActive = v;
    public void Peek() => RequestPeek();
    public override System.Windows.FrameworkElement CreateView(ViewSlot slot) => new System.Windows.Controls.Border { Width = 10, Height = 10 };
    public override bool Open() { Opened++; return Opens; }
}

static partial class LogicMain
{
    // Each package adds its own body in its own file; with no body these compile to nothing.
    static partial void BandTests();
    static partial void VolumeKeyTests();
    static partial void ScreenshotTests();
    static partial void TouchTests();
    static partial void ClipTests();
    static partial void JoinTests();

    static readonly StringBuilder Out = new();
    static int _fail, _pass;
    static void Check(string what, object got, object want)
    {
        if (Equals(got, want)) _pass++;
        else { _fail++; Out.AppendLine($"FAIL {what}: got {got}, want {want}"); }
    }
    static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += (_, _) => { t.Stop(); frame.Continue = false; };
        t.Start();
        Dispatcher.PushFrame(frame);
    }

    static void SettingsFileTests()
    {
        var folder = System.IO.Directory.CreateTempSubdirectory("shourznotch-settings-").FullName;
        var file = System.IO.Path.Combine(folder, "settings.json");
        const string text = "{\"general\":{\"Scale\":1.2},\"phone\":{}}";
        System.IO.File.WriteAllText(file, text);
        SettingsStore store;
        using (new System.IO.FileStream(file, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.None))
            store = new SettingsStore(folder, inMemory: false);
        store.Get<GeneralSettings>(GeneralSettings.Section);
        store.Save(GeneralSettings.Section);
        store.Flush();
        Check("settings: a file that could not be read is never written over", System.IO.File.ReadAllText(file), text);
        System.IO.Directory.Delete(folder, true);
    }

    static string Places(params Act[] ranked)
    {
        var (centre, left, right) = ActivityManager.Arrange(ranked.OrderByDescending(a => a.Priority).ToList());
        return $"{left?.Id ?? "-"} [{centre?.Id ?? "-"}] {right?.Id ?? "-"}";
    }

    static void CircleTests(ActivityManager manager, IslandSurface surface, IslandController c)
    {
        var music = new Act("music", 60); var timer = new Act("timer", 80);
        var claude = new Act("claude", 40) { Prefers = CircleSide.Right };
        var downloads = new Act("downloads", 20) { Prefers = CircleSide.Left, Satellite = true };
        var waiting = new Act("claude", 85) { Prefers = CircleSide.Right };

        Check("nothing", Places(), "- [-] -");
        var shy = new Act("memory", 70) { Prefers = CircleSide.None };
        Check("one with no place is never seated", Places(shy), "- [-] -");
        Check("but takes the middle when opened", ActivityManager.Arrange(new Act[] { shy }, shy).Centre?.Id, "memory");
        Check("downloads alone sits left, never middle", Places(downloads), "downloads [-] -");
        Check("music and downloads", Places(music, downloads), "downloads [music] -");
        Check("music and claude", Places(music, claude), "- [music] claude");
        Check("claude alone takes the middle", Places(claude), "- [claude] -");
        Check("claude and downloads", Places(claude, downloads), "downloads [claude] -");
        Check("all three", Places(music, claude, downloads), "downloads [music] claude");
        Check("timer pushes music right", Places(timer, music), "- [timer] music");
        Check("timer, music, downloads", Places(timer, music, downloads), "downloads [timer] music");
        Check("waiting claude moves music right", Places(waiting, music, downloads), "downloads [claude] music");
        Check("downloads keeps its circle: the lowest of the rest waits", Places(timer, music, claude, downloads), "downloads [timer] music");

        var calendar = new Act("calendar", 15) { Prefers = CircleSide.Outer, Satellite = true };
        var loud = new Act("loud", 90) { Prefers = CircleSide.Outer, Satellite = true };
        Check("an outer activity takes neither circle", Places(calendar), "- [-] -");
        Check("however high it ranks", Places(music, loud), "- [music] -");
        Check("downloads stays left beside the calendar", Places(music, downloads, calendar), "downloads [music] -");
        Check("and the two circles are as without it", Places(music, claude, downloads, calendar), "downloads [music] claude");
        Check("also with a fourth", Places(timer, music, claude, calendar), "music [timer] claude");
        Check("an opened calendar takes the middle", ActivityManager.Arrange(new Act[] { music, calendar }, calendar).Centre?.Id ?? "", "calendar");

        // live: the same placing through the manager and controller
        foreach (var a in new[] { music, timer, claude, downloads, waiting }) if (a != waiting) manager.Register(a);
        manager.DismissCurrent(false); c.SetMode(WindowMode.Normal); c.Collapse(); c.PointerAway(TimeSpan.FromSeconds(3));
        downloads.On(true); Check("only downloads: island stays idle", c.State, IslandState.Idle);
        c.SetMode(WindowMode.Maximised); Check("only downloads over maximised: thin line", c.State, IslandState.Line);
        c.SetMode(WindowMode.Normal);
        music.On(true); claude.On(true);
        Check("music middle", surface.Attached?.Id ?? "", "music");

        c.Click(downloads); Check("click on the downloads circle opens it", c.State == IslandState.Expanded && surface.Attached?.Id == "downloads", true);
        c.Escape(); Check("and closing puts it back", surface.Attached?.Id ?? "", "music");
        c.Hold(claude); Check("hold on a circle opens it", surface.Attached?.Id ?? "", "claude");
        c.Escape();

        c.Click(music); Check("tap a circle: its card opens", (c.State, surface.Attached?.Id), (IslandState.Expanded, "music"));
        c.Escape(); manager.Promote(claude);
        var urgent = new Act("urgent", 85); manager.Register(urgent); urgent.On(true);
        Check("urgent beats a tap", surface.Attached?.Id ?? "", "urgent");
        urgent.On(false); Check("tap holds again afterwards", surface.Attached?.Id ?? "", "claude");
        manager.Unregister(urgent);
        timer.On(true); manager.Cycle(1);
        Check("cycling never lands on downloads", manager.Active[0].Id != "downloads", true);
        foreach (var a in new[] { music, timer, claude, downloads }) { a.On(false); manager.Unregister(a); }
    }

    [STAThread]
    static int Main()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Log.Init(System.IO.Path.GetFullPath("logic-log.txt"));
        var store = new SettingsStore(System.IO.Path.GetTempPath(), inMemory: true);
        var g = store.Get<GeneralSettings>(GeneralSettings.Section);
        var manager = new ActivityManager(Dispatcher.CurrentDispatcher);
        var surface = new IslandSurface();
        var c = new IslandController(surface, manager, store, Dispatcher.CurrentDispatcher);
        int keyboard = 0;
        bool hasKeyboard = false;
        c.RequestKeyboard = () => { keyboard++; hasKeyboard = true; };
        c.ReleaseKeyboard = () => hasKeyboard = false;
        c.HasKeyboard = () => hasKeyboard;
        c.SetPages(new[]
        {
            new PanelPage { Id = "a", Title = "A", Glyph = "a", Order = 1, Create = () => new System.Windows.Controls.Grid() },
            new PanelPage { Id = "b", Title = "B", Glyph = "b", Order = 2, Height = 240, Create = () => new System.Windows.Controls.Grid(), NeedsKeyboard = true },
        });
        var music = new Act("music", 60);
        var timer = new Act("timer", 80);
        var low = new Act("low", 10);
        manager.Register(music); manager.Register(timer); manager.Register(low);

        c.Update();
        Check("default setting is auto", g.OverMaximised, "auto");
        Check("start idle", c.State, IslandState.Idle);
        music.On(true); Check("activity -> compact", c.State, IslandState.Compact);
        music.On(false); Check("inactive -> idle", c.State, IslandState.Idle);

        // maximised, auto
        c.SetMode(WindowMode.Maximised); Check("auto, nothing -> line", c.State, IslandState.Line);
        music.On(true); Check("auto, active -> compact", c.State, IslandState.Compact);
        Pump(2700); Check("auto, stays compact after peek", c.State, IslandState.Compact);
        music.On(false); Check("auto, inactive -> line", c.State, IslandState.Line);

        g.OverMaximised = GeneralSettings.OverLine; c.Update();
        music.On(true); Check("line mode, new activity peeks", c.State, IslandState.Compact);
        Pump(2800); Check("line mode, peek ends", c.State, IslandState.Line);
        music.Peek(); Check("line mode, requested peek", c.State, IslandState.Compact);
        Pump(2800); Check("line mode, requested peek ends", c.State, IslandState.Line);
        g.OverMaximised = GeneralSettings.OverStay; c.Update(); Check("stay mode compact", c.State, IslandState.Compact);
        g.OverMaximised = GeneralSettings.OverLine; c.Update();

        // hover the line
        c.PointerOver(null); Check("hover line, not yet", c.State, IslandState.Line);
        Pump(260); Check("hover 180ms reveals", c.State, IslandState.Compact);
        Pump(500); Check("then 400ms expands", c.State, IslandState.Expanded);
        c.PointerAway(TimeSpan.Zero); Check("still expanded at 0ms away", c.State, IslandState.Expanded);
        c.PointerAway(TimeSpan.FromMilliseconds(520)); Check("away 500ms collapses (still revealed)", c.State, IslandState.Compact);
        c.PointerAway(TimeSpan.FromMilliseconds(620)); Check("away 600ms back to line", c.State, IslandState.Line);

        // full screen and alerts
        g.OverMaximised = GeneralSettings.OverAuto;
        c.SetMode(WindowMode.Normal);
        c.SetMode(WindowMode.FullScreen); Check("fullscreen -> hidden", c.State, IslandState.Hidden);
        var minor = new IslandAlert { Key = "minor", Priority = 0, Duration = TimeSpan.FromSeconds(1) };
        var important = new IslandAlert { Key = "imp", Priority = 60, Duration = TimeSpan.FromMilliseconds(600) };
        var critical = new IslandAlert { Key = "crit", Priority = 100, Shape = AlertShape.Expanded, Duration = TimeSpan.FromMilliseconds(600) };
        manager.Post(minor); manager.Post(important);
        Check("nothing covers fullscreen", c.State, IslandState.Hidden);
        Check("no current in fullscreen", manager.CurrentAlert == null, true);
        c.OpenPanel(); Check("no panel in fullscreen", c.State, IslandState.Hidden);
        c.SetMode(WindowMode.Normal); Check("waiting alert shows after fullscreen", manager.CurrentAlert?.Key ?? "", "imp");
        Check("alert state", c.State, IslandState.AlertWide);
        Pump(800); Check("alert expires", c.State, IslandState.Compact);
        Check("minor was dropped", manager.CurrentAlert == null, true);

        // panel and alerts
        c.OpenPanel("a"); Check("open panel", c.State, IslandState.Panel);
        manager.Post(minor); Check("panel: low dropped", c.State, IslandState.Panel);
        manager.Post(important); Check("panel: 50-99 waits", c.State, IslandState.Panel);
        manager.Post(critical); Check("panel: critical shows", c.State, IslandState.AlertExpanded);
        Pump(800); Check("returns to panel", c.State, IslandState.Panel);
        c.Collapse(); Check("waiting alert after close", c.State, IslandState.AlertWide);
        manager.Dismiss("imp"); Check("dismiss by key", c.State, IslandState.Compact);

        // queue: same instance restarts, queued cuts the current to 1.5 s
        var vol = new IslandAlert { Key = "vol", Duration = TimeSpan.FromMilliseconds(500) };
        manager.Post(vol); Pump(350); manager.Post(vol); Pump(350); Check("repost restarts timer", manager.CurrentAlert?.Key ?? "", "vol");
        Pump(300); Check("then expires", manager.CurrentAlert == null, true);
        var first = new IslandAlert { Key = "one", Duration = TimeSpan.FromSeconds(10) };
        var second = new IslandAlert { Key = "two", Duration = TimeSpan.FromSeconds(1) };
        manager.Post(first); manager.Post(second); Check("first stays", manager.CurrentAlert?.Key ?? "", "one");
        Pump(1700); Check("first cut to 1.5s", manager.CurrentAlert?.Key ?? "", "two");
        Pump(1200); Check("queue empty", manager.CurrentAlert == null, true);
        for (int i = 0; i < 9; i++) manager.Post(new IslandAlert { Key = "q" + i, Priority = i, Duration = TimeSpan.FromMilliseconds(30) });
        Pump(800); Check("queue drains", manager.CurrentAlert == null, true);

        // alert click and hover pause
        int clicked = 0, dismissed = 0;
        var click = new IslandAlert { Key = "c", Duration = TimeSpan.FromMilliseconds(500), Clicked = () => clicked++, Dismissed = () => dismissed++ };
        manager.Post(click); c.PointerOver(null); Pump(900); Check("hover pauses alert", manager.CurrentAlert?.Key ?? "", "c");
        c.Click(null); Check("click runs Clicked", clicked, 1); Check("and removes it", c.State, IslandState.Compact);
        c.PointerAway(TimeSpan.FromSeconds(2));
        manager.Post(click); Check("right-click dismisses", c.RightClick(), true); Check("Dismissed ran", dismissed, 1);

        // clicks, gestures
        music.Opens = false; c.Click(null); Check("click compact, nothing to open -> expand", c.State, IslandState.Expanded);
        c.Escape(); Check("escape", c.State, IslandState.Compact);
        music.Opens = true; int before = music.Opened; c.Click(null); Check("click compact opens app", music.Opened, before + 1); Check("stays compact", c.State, IslandState.Compact);
        g.ClickOpensApp = false; c.Click(null); Check("click expands if set", c.State, IslandState.Expanded); g.ClickOpensApp = true;
        c.Click(null); Check("click expanded opens app and collapses", c.State, IslandState.Compact);
        c.Hold(null); Check("hold expands", c.State, IslandState.Expanded);
        c.Swipe(SwipeDirection.Up); Check("swipe up collapses", c.State, IslandState.Compact);
        c.Swipe(SwipeDirection.Down); Check("swipe down expands", c.State, IslandState.Expanded);
        c.Swipe(SwipeDirection.Down); Check("swipe down again -> panel", c.State, IslandState.Panel);
        Pump(250); c.Wheel(-1, true, false);
        c.Swipe(SwipeDirection.Up); Check("swipe up closes panel", c.State, IslandState.Compact);
        Pump(250); c.Wheel(-1, false, false); Check("wheel down -> panel", c.State, IslandState.Panel);
        c.Collapse();

        // pages and keyboard
        keyboard = 0;
        c.OpenPanel("b"); Check("keyboard page takes keyboard", keyboard > 0, true); Check("panel b", surface.Panel.CurrentPageId ?? "", "b"); Check("page height", surface.TargetHeight, 240.0);
        Pump(250); c.Wheel(1, false, true); Check("wheel up over tabs: previous", surface.Panel.CurrentPageId ?? "", "a");
        c.Collapse(); Check("keyboard released", hasKeyboard, false);
        c.TogglePanel(); Check("hotkey opens", c.State, IslandState.Panel); Check("with keyboard", hasKeyboard, true);
        c.TogglePanel(); Check("hotkey closes", c.State, IslandState.Compact);

        // auto close rules
        c.OpenPanel("a"); c.PointerOver(null);
        c.PointerAway(TimeSpan.FromMilliseconds(1100)); Check("panel stays before 1200", c.State, IslandState.Panel);
        using (c.HoldOpen()) { c.PointerAway(TimeSpan.FromSeconds(3)); Check("held open", c.State, IslandState.Panel); }
        c.PointerAway(TimeSpan.FromMilliseconds(1300)); Check("panel closes after 1200", c.State, IslandState.Compact);
        c.OpenPanel("a"); c.PointerAway(TimeSpan.FromSeconds(9)); Check("never entered: stays", c.State, IslandState.Panel);
        c.OutsideActivity(); Check("another program in front closes it", c.State, IslandState.Compact);

        // several activities
        timer.On(true); Check("higher priority attached", manager.Active[0].Id, "timer");
        low.On(true); Check("order", string.Join(",", manager.Active.Select(a => a.Id)), "timer,music,low");
        Pump(250); c.Wheel(-1, true, false); Check("cycle previous wraps", manager.Active[0].Id, "low");
        c.Swipe(SwipeDirection.Left); Check("swipe cycles next", manager.Active[0].Id, "timer");
        c.Click(music); Check("a circle click opens, it does not reorder", manager.Active[0].Id != "music" && surface.Attached?.Id == "music", true);
        c.Escape(); manager.Promote(music); Check("promote puts it first", manager.Active[0].Id, "music");
        music.On(false); Check("promotion ends with activity", manager.Active[0].Id, "timer");
        c.Expand(); timer.On(false); low.On(false); Check("expanded with nothing left closes", c.State, IslandState.Idle);
        manager.Unregister(music); Check("unregister ok", manager.Active.Count, 0);

        // alerts over maximised switched off, pause
        g.AlertsOverMaximised = false; c.SetMode(WindowMode.Maximised);
        manager.Post(new IslandAlert { Key = "m", Priority = 10 }); Check("blocked over maximised", manager.CurrentAlert == null, true);
        c.SetMode(WindowMode.Normal); g.AlertsOverMaximised = true; c.Update();
        manager.PauseAlerts(TimeSpan.FromHours(1)); manager.Post(new IslandAlert { Key = "p", Priority = 50 }); Check("paused drops", manager.CurrentAlert == null, true);
        manager.PauseAlerts(TimeSpan.Zero);

        // resting on a small circle brings that activity forward and opens it
        var lead = new Act("lead", 80); var song = new Act("song", 60);
        manager.Register(lead); manager.Register(song);
        manager.DismissCurrent(false); c.Collapse(); c.PointerAway(TimeSpan.FromSeconds(3)); Pump(2600);
        lead.On(true); song.On(true);
        Check("higher priority is attached", manager.Active[0].Id, "lead");
        c.PointerOver(song); Check("circle hover, not yet", c.State, IslandState.Compact);
        Pump(360);
        Check("circle hover expands", c.State, IslandState.Expanded);
        Check("circle hover shows it in the middle", surface.Attached?.Id ?? "", "song");
        Check("but the ranking is unchanged", manager.Active[0].Id, "lead");
        c.PointerStillNear(lead); Pump(360);
        Check("expanded island is not swapped by a passing circle", surface.Attached?.Id ?? "", "song");
        c.PointerAway(TimeSpan.FromMilliseconds(700));
        Check("closing gives the middle back", c.State == IslandState.Compact && surface.Attached?.Id == "lead", true);
        g.HoverExpands = false; c.PointerOver(song); Pump(360);
        Check("switched off: circle hover does nothing", c.State, IslandState.Compact);
        g.HoverExpands = true; c.PointerAway(TimeSpan.FromSeconds(1));
        lead.On(false); song.On(false);

        CircleTests(manager, surface, c);
        ClaudeSessionTests();
        ClaudeFeatureTests();
        RelayTests();
        ScreenTests();
        DownloadTests();
        CalendarTests();
        PerfTests();
        ArrowTests();
        MoveTests();
        HideTests();
        LeakTests();
        ClockTests();
        SettingsFileTests();
        FadeTests();
        RevitAskTests();
        SmartTests();
        AwayTests();
        SixTests();
        ClaudeAgentTests();
        BandTests();
        VolumeKeyTests();
        ScreenshotTests();
        TouchTests();
        ClipTests();
        JoinTests();

        Check("no swallowed exceptions", Log.Failures, 0);
        Out.AppendLine($"{_pass} passed, {_fail} failed");
        System.IO.File.WriteAllText("logic-result.txt", Out.ToString());
        return _fail;
    }
}
