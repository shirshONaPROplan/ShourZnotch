using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using ShourZnotch.Features.Calendar;
using ShourZnotch.Features.Downloads;
using ShourZnotch.Features.Studio;

namespace ShourZnotch.Core;

static partial class LogicMain
{
    /// Thousands of the things that happen all day, then a full collection: what is still held must not have grown.
    static void LeakTests()
    {
        var manager = new ActivityManager(Dispatcher.CurrentDispatcher);
        var surface = new IslandSurface();
        var c = new IslandController(surface, manager, new SettingsStore(System.IO.Path.GetTempPath(), inMemory: true), Dispatcher.CurrentDispatcher);
        var files = new List<DownloadItem> { new(@"C:\s\a.pdf", 10, DateTime.Now) };
        var downloads = new DownloadsActivity(() => files, null, () => false);
        var claude = new ClaudeActivity(() => false);
        var song = new Act("song", 60);
        var calendar = new CalendarActivity(new DateTime(2026, 1, 1), CultureInfo.InvariantCulture);
        manager.Register(downloads); manager.Register(claude); manager.Register(song); manager.Register(calendar);
        void Layout() { surface.Measure(new Size(640, 440)); surface.Arrange(new Rect(0, 0, 640, 440)); surface.UpdateLayout(); }

        void Day(int rounds)
        {
            for (int i = 0; i < rounds; i++)
            {
                var state = (SessionState)(i % 3);
                claude.Show(true, new[] { new SessionRow("Session " + i % 7, state, false, TimeSpan.FromMinutes(i % 50)) });
                if (i % 5 == 0) song.On(i % 10 == 0);
                if (i % 7 == 0) c.Click(downloads);
                if (i % 7 == 3) c.Escape();
                if (i % 9 == 0) c.Click(claude);
                if (i % 13 == 0) c.Click(calendar);
                if (i % 11 == 0) { manager.Post(new IslandAlert { Key = "a" + i % 3, Leading = () => new DownloadIcon(16) }); manager.Dismiss("a" + i % 3); }
                downloads.Arrived(1);
                for (int f = 0; f < 4; f++) surface.Step(0.016);
                if (i % 25 == 0) Layout();
            }
            c.Escape();
            for (int f = 0; f < 200; f++) surface.Step(0.016);
            Layout();
            Pump(200);
        }
        long Held()
        {
            for (int i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); Pump(50); }
            return GC.GetTotalMemory(true);
        }

        c.Update(); Day(500);
        long before = Held();
        Day(3000);
        long after = Held();
        double grew = (after - before) / 1048576.0;
        Out.AppendLine($"memory held after 3000 more changes: {grew:+0.00;-0.00} MB");
        Check("nothing piles up", grew < 3, true);
    }
}
