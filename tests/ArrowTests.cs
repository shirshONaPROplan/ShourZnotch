using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using ShourZnotch.Features.Downloads;
using ShourZnotch.Features.Studio;

namespace ShourZnotch.Core;

static partial class LogicMain
{
    /// Every element of a type that would be seen: visible, not faded out, all the way up.
    static List<T> Seen<T>(DependencyObject root) where T : UIElement
    {
        var found = new List<T>();
        void Walk(DependencyObject d, double o)
        {
            if (d is UIElement e)
            {
                if (e.Visibility != Visibility.Visible) return;
                o *= e.Opacity;
                if (o < 0.05) return;
                if (e is T wanted) found.Add(wanted);
            }
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) Walk(VisualTreeHelper.GetChild(d, i), o);
        }
        Walk(root, 1);
        return found;
    }

    /// Random hovering, clicking and activity changes, with transitions cut off half way. Whenever the island has
    /// come to rest as a pill, the Downloads arrow must be in the left circle and nowhere else, and whatever is in
    /// the middle must have its own mark.
    static void ArrowTests()
    {
        int failures = 0, rests = 0;
        for (int seed = 0; seed < 400 && failures == 0; seed++)
        {
            var random = new Random(seed);
            var manager = new ActivityManager(Dispatcher.CurrentDispatcher);
            var surface = new IslandSurface();
            var store = new SettingsStore(System.IO.Path.GetTempPath(), inMemory: true);
            var c = new IslandController(surface, manager, store, Dispatcher.CurrentDispatcher);
            var files = new List<DownloadItem> { new(@"C:\s\a.pdf", 10, DateTime.Now) };
            var downloads = new DownloadsActivity(() => files, null, () => false);
            var claude = new ClaudeActivity(() => false);
            var song = new Act("song", 60);
            manager.Register(downloads); manager.Register(claude); manager.Register(song);
            var history = new List<string>();
            SessionRow Row(SessionState state) => new("Website", state, false, TimeSpan.FromMinutes(8));
            void Layout() { surface.Measure(new Size(640, 440)); surface.Arrange(new Rect(0, 0, 640, 440)); surface.UpdateLayout(); }
            c.Update(); Layout();

            var operations = new (string Name, Action Do)[]
            {
                ("click downloads", () => c.Click(downloads)),
                ("hold downloads", () => c.Hold(downloads)),
                ("click claude", () => c.Click(claude)),
                ("hold claude", () => c.Hold(claude)),
                ("click island", () => c.Click(null)),
                ("hover island", () => c.PointerOver(null)),
                ("pointer away", () => c.PointerAway(TimeSpan.FromSeconds(2))),
                ("escape", () => c.Escape()),
                ("wheel down", () => c.Wheel(-1, false, false)),
                ("swipe left", () => c.Swipe(SwipeDirection.Left)),
                ("swipe up", () => c.Swipe(SwipeDirection.Up)),
                ("claude working", () => claude.Show(true, new[] { Row(SessionState.Working) })),
                ("claude waiting", () => claude.Show(true, new[] { Row(SessionState.Waiting) })),
                ("claude done", () => claude.Show(true, new[] { Row(SessionState.Done) })),
                ("claude gone", () => claude.Show(false, Array.Empty<SessionRow>())),
                ("song on", () => song.On(true)),
                ("song off", () => song.On(false)),
                ("maximised", () => c.SetMode(WindowMode.Maximised)),
                ("normal", () => c.SetMode(WindowMode.Normal)),
                ("full screen", () => c.SetMode(WindowMode.FullScreen)),
                ("file arrives", () => downloads.Arrived(1)),
            };

            for (int step = 0; step < 40 && failures == 0; step++)
            {
                var op = operations[random.Next(operations.Length)];
                history.Add(op.Name);
                op.Do();
                // let the animation run for a while, sometimes to the end, mostly not
                int frames = random.Next(4) == 0 ? 60 : random.Next(6);
                for (int i = 0; i < frames; i++) surface.Step(0.016);
                history.Add($"({frames} frames)");
                if (random.Next(4) != 0) continue;

                c.SetMode(WindowMode.Normal);
                c.Escape();
                for (int i = 0; i < 200; i++) surface.Step(0.016);
                Layout();
                if (c.State is not (IslandState.Compact or IslandState.Idle)) continue;
                rests++;
                var (centre, left, _) = ActivityManager.Arrange(manager.Active);
                var arrows = Seen<DownloadIcon>(surface);
                var where = arrows.Select(a => a.TransformToAncestor(surface).Transform(new Point(a.Width / 2, 0)).X).ToList();
                bool arrowRight = left == downloads
                    ? arrows.Count == 1 && where[0] < 320 - surface.BodyWidth / 2
                    : arrows.Count == 0;
                int marks = Seen<ClaudeIndicator>(surface).Count;
                bool claudeRight = claude.IsActive ? marks == 1 : marks == 0;
                if (arrowRight && claudeRight) continue;
                failures++;
                Out.AppendLine($"seed {seed} step {step}: arrows at [{string.Join(",", where.Select(x => (int)x))}], body {surface.BodyWidth:0}, " +
                               $"centre {centre?.Id ?? "-"}, left {left?.Id ?? "-"}, claude marks {marks} (active {claude.IsActive})");
                Out.AppendLine("  after: " + string.Join(" > ", history.TakeLast(24)));
            }
        }
        Check($"one arrow and one mark in every resting pill ({rests} checked)", failures, 0);
    }
}
