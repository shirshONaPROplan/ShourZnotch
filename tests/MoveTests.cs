using System.IO;
using System.Windows.Media;
using System.Windows.Threading;
using ShourZnotch.Features.Move;
using ShourZnotch.Features.Studio;

namespace ShourZnotch.Core;

static partial class LogicMain
{
    sealed class FakeIsland : IIslandHost
    {
        public nint Hwnd => 0;
        public IslandState State { get; set; } = IslandState.Idle;
        public event EventHandler? StateChanged { add { } remove { } }
        public readonly Dictionary<string, Color> Dots = new();
        public readonly Dictionary<string, IslandMark> Marks = new();
        public SideNote? Beside;
        public void ShowBeside(SideNote? note) => Beside = note;
        public LiveActivity? Asked;
        public void Open(LiveActivity activity) => Asked = activity;
        public void SetMark(string key, IslandMark? mark) { if (mark != null) Marks[key] = mark; else Marks.Remove(key); }
        public int Collapsed;
        public string? Opened;
        public void Expand() { }
        public void Collapse() => Collapsed++;
        public void OpenPanel(string? pageId = null) => Opened = pageId;
        public void RequestKeyboard() { }
        public void ReleaseKeyboard() { }
        public IDisposable HoldOpen() => new MemoryStream();
        public IDisposable AddMessageHook(Action<int, nint, nint> hook) => new MemoryStream();
        public void SetIndicator(string key, Color? color) { if (color is { } c) Dots[key] = c; else Dots.Remove(key); }
    }

    /// The Move feature with a made-up clock and keyboard.
    sealed class Desk : IDisposable
    {
        public DateTime Now = new(2026, 12, 22, 9, 0, 0);
        public DateTime LastInput;
        public bool Video, DoNotDisturb;
        public int Cues, Summaries;
        public string LastSummary = "";
        public readonly ActivityManager Manager = new(Dispatcher.CurrentDispatcher);
        public readonly FakeIsland Island = new();
        public readonly SettingsStore Store;
        public readonly MoveFeature Feature;
        readonly FeatureContext _context;

        public Desk(string name, bool keep = false, DateTime? at = null)
        {
            var folder = Path.Combine(Path.GetTempPath(), "shourznotch-move-" + name);
            if (!keep && Directory.Exists(folder)) Directory.Delete(folder, true);
            Directory.CreateDirectory(folder);
            if (at is { } start) Now = start;
            LastInput = Now;
            Store = new SettingsStore(folder, inMemory: true);
            _context = new FeatureContext
            {
                Activities = Manager, Island = Island, Foreground = new Front(), Settings = Store, Services = new ServiceHub(),
                Dispatcher = Dispatcher.CurrentDispatcher, Log = _ => { },
            };
            Feature = new MoveFeature { Now = () => Now, Idle = () => Now - LastInput, Playing = () => Video, WindowsQuiet = () => DoNotDisturb };
            Feature.Start(_context);
        }

        string? _summary;
        void Look()
        {
            if (Island.Beside?.Text == "Time to walk") { Cues++; Island.Beside = null; }
            if (Feature.Yesterday != _summary)
            {
                _summary = Feature.Yesterday;
                Summaries++;
                LastSummary = _summary ?? "";
            }
        }

        public void Work(double minutes) => Pass(minutes, typing: true);
        public void Rest(double minutes) => Pass(minutes, typing: false);
        void Pass(double minutes, bool typing)
        {
            for (int i = 0; i < (int)Math.Round(minutes * 4); i++)
            {
                Now = Now.AddSeconds(15);
                if (typing) LastInput = Now;
                Feature.Tick();
                Look();
            }
        }

        public void Lock(double minutes)
        {
            Feature.Lock();
            Now = Now.AddMinutes(minutes);
            LastInput = Now;
            Feature.Unlock();
            Look();
        }

        public double Sitting => Feature.Tracker.Sitting.TotalMinutes;
        public MoveDay Today => Feature.Tracker.Today(Now);
        public bool Icon => Manager.Active.Any(a => a.Id == "move");
        public void Dispose() => Feature.Stop();
    }

    static void MoveTests()
    {
        using (var d = new Desk("a"))
        {
            d.Work(29);
            Check("no icon before 30 min", d.Icon, false);
            Check("no cue before 30 min", d.Cues, 0);
            d.Work(1.5);
            Check("icon at 30 min", d.Icon, true);
            Check("one cue", d.Cues, 1);
            d.Work(13);
            Check("no second cue within 15 min", d.Cues, 1);
            Check("the icon stays", d.Icon, true);
            d.Work(3);
            Check("again after 15 min", d.Cues, 2);

            d.Rest(3);
            Check("3 quiet minutes is not a break", d.Today.Breaks, 0);
            d.Work(1);
            Check("and sitting goes on", d.Sitting > 47, true);
            d.Rest(4.5);
            Check("4 quiet minutes is a break", d.Today.Breaks, 1);
            Check("the count resets", d.Sitting, 0.0);
            Check("the icon goes", d.Icon, false);
            d.Rest(3.5);
            d.Work(0.25);
            Check("break time from the last key press", Math.Round(d.Today.BreakSeconds / 60), 8.0);
            d.Rest(40); d.Work(1);
            Check("one break adds at most 15 min", Math.Round(d.Today.BreakSeconds / 60), 23.0);
        }

        using (var d = new Desk("video"))
        {
            d.Work(10); d.Video = true; d.Rest(25);
            Check("video without a key press counts as sitting", d.Sitting > 34, true);
            Check("and is not a break", d.Today.Breaks, 0);
            d.Video = false; d.Rest(1);
            Check("video over, still not touching: a break from the last key press", d.Today.Breaks, 1);
        }

        using (var d = new Desk("lock"))
        {
            d.Work(20); d.Lock(0.5);
            Check("a short lock changes nothing", $"{d.Today.Breaks}/{d.Sitting >= 19.5}", "0/True");
            d.Lock(10);
            Check("a 10 min lock is a break", $"{d.Today.Breaks}/{d.Sitting}", "1/0");
            d.Work(10);
            var before = d.Today.Breaks;
            d.Lock(10 * 60);
            Check("a night locked is not a break", d.Today.Breaks, before);
        }

        using (var d = new Desk("sleep"))
        {
            d.Work(20);
            d.Now = d.Now.AddMinutes(20); d.LastInput = d.Now; d.Feature.Tick();
            Check("a gap between ticks is sleep: a break", d.Today.Breaks, 1);
            Check("and nothing is counted for it", d.Sitting < 1, true);
        }

        using (var d = new Desk("buttons"))
        {
            d.Work(31);
            d.Feature.Tracker.Snooze(d.Now);
            d.Work(4);
            Check("snoozed: no cue", d.Cues, 1);
            Check("snoozed: icon stays", d.Icon, true);
            d.Work(2);
            Check("snooze over: cue again", d.Cues, 2);
            d.Feature.Tracker.TookBreak(d.Now, TimeSpan.FromMinutes(5));
            Check("I took a break", $"{d.Today.Breaks}/{d.Sitting}/{d.Today.BreakSeconds}", "1/0/300");
            d.Work(1); d.Rest(6); d.Work(1);
            Check("walking off right after is the same break", d.Today.Breaks, 1);
        }

        using (var d = new Desk("quiet"))
        {
            d.Manager.PauseAlerts(TimeSpan.FromHours(1));
            d.Work(35);
            Check("alerts paused: no cue, icon shows", $"{d.Cues}/{d.Icon}", "0/True");
            d.Manager.PauseAlerts(TimeSpan.Zero); d.Work(0.5);
            Check("cue once the pause ends", d.Cues, 1);
            d.Work(15); d.Island.State = IslandState.Hidden;
            int before = d.Cues; d.Work(20);
            Check("full screen: waits", d.Cues, before);
            d.Island.State = IslandState.Idle; d.Work(0.25);
            Check("and appears afterwards", d.Cues, before + 1);
            d.DoNotDisturb = true; d.Work(20); before = d.Cues; d.Work(5);
            Check("Windows do-not-disturb: waits", d.Cues, before);
            d.DoNotDisturb = false;

            var jury = d.Store.Get<JurySettings>(JurySettings.Section);
            var when = d.Now.AddMinutes(100);
            jury.Date = when.Date; jury.Time = when.ToString("HH:mm");
            d.Work(20); Check("jury under 2 h: quiet", d.Feature.Quiet(d.Now), true);
            jury.Date = null; Check("no jury date: not quiet", d.Feature.Quiet(d.Now), false);
        }

        using (var d = new Desk("eye"))
        {
            d.Work(19.5); Check("no eye dot before 20 min", d.Island.Dots.ContainsKey("eye"), false);
            d.Work(1); Check("eye dot at 20 min", d.Island.Dots.ContainsKey("eye"), true);
            d.Island.Dots.Clear();
            d.Work(20); Check("again 20 min later, away from any walk cue", d.Island.Dots.ContainsKey("eye"), true);
            d.Island.Dots.Clear();
            d.Store.Get<MoveSettings>(MoveSettings.Section).EyeCue = false;
            d.Work(45); Check("switched off", d.Island.Dots.ContainsKey("eye"), false);
        }

        using (var d = new Desk("eye-near"))
        {
            d.Store.Get<MoveSettings>(MoveSettings.Section).EyeMinutes = 30;
            d.Work(32); Check("skipped beside the walk cue", d.Island.Dots.ContainsKey("eye"), false);
        }

        using (var d = new Desk("days"))
        {
            d.Work(40); d.Rest(6); d.Work(20);
        }
        var text = File.ReadAllText(Path.Combine(Path.GetTempPath(), "shourznotch-move-days", "move.json"));
        Check("only daily totals are stored", text.Contains("\"SittingSeconds\"") && !text.Contains("Revit") && text.Length < 300, true);
        using (var d = new Desk("days", keep: true, at: new DateTime(2026, 12, 23, 8, 30, 0)))
        {
            Pump(6600);          // the delayed summary after starting
            d.Work(0.5);
            Check("first use of a new day sums up yesterday", d.Summaries, 1);
            Check("in words", d.LastSummary.StartsWith("Yesterday: ") && d.LastSummary.EndsWith("sitting, 1 break"), true);
            d.Lock(5);
            d.Feature.Summarise();
            Check("only once a day", d.Summaries, 1);
            Check("a new day starts from nothing", d.Today.Breaks <= 1, true);
        }
        using (var d = new Desk("days", keep: true, at: new DateTime(2026, 12, 28, 8, 30, 0)))
        {
            d.Feature.Summarise(); d.Work(0.25);
            // the 23rd had only seconds of sitting, so the last real day is Tuesday the 22nd
            Check("after a gap the weekday is named", d.LastSummary.StartsWith("Tuesday: "), true);
        }

        using (var d = new Desk("places"))
        {
            var surface = new IslandSurface();
            var c = new IslandController(surface, d.Manager, d.Store, Dispatcher.CurrentDispatcher);
            var music = new Act("music", 60); var claude = new Act("claude", 40) { Prefers = CircleSide.Right };
            var downloads = new Act("downloads", 20) { Prefers = CircleSide.Left, Satellite = true };
            d.Manager.Register(music); d.Manager.Register(claude); d.Manager.Register(downloads);
            d.Work(31);
            c.SetMode(WindowMode.Maximised); c.Update();
            Check("alone over a maximised window: thin line", c.State, IslandState.Line);
            music.On(true); claude.On(true); downloads.On(true);
            var (centre, left, right) = ActivityManager.Arrange(d.Manager.Active);
            Check("all four: downloads keeps the left, the walk waits", $"{left?.Id} [{centre?.Id}] {right?.Id}", "downloads [music] claude");
            foreach (var a in new[] { music, claude, downloads }) d.Manager.Unregister(a);
        }
    }
}
