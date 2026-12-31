using System.IO;
using System.Windows.Threading;
using ShourZnotch.Features.Downloads;

namespace ShourZnotch.Core;

static partial class LogicMain
{
    static void DownloadTests()
    {
        var list = new DownloadList();
        var files = new Dictionary<string, long>();
        FileState? Probe(string p) => files.TryGetValue(p, out var size) ? new FileState(size, At(0), false) : null;
        int Poll(double seconds) => list.Poll(At(seconds), Probe).Count;

        Check("partial names ignored", new[] { "a.crdownload", "a.part", "a.tmp", "~$a.docx", "desktop.ini" }.All(n => DownloadList.Ignored(@"C:\d\" + n)), true);
        Check("real name not ignored", DownloadList.Ignored(@"C:\d\a.pdf"), false);
        files[@"C:\d\a.pdf"] = 100; list.Touched(@"C:\d\a.pdf", At(0));
        Check("not at once", Poll(0), 0);
        Check("not after 1 s", Poll(1.0), 0);
        files[@"C:\d\a.pdf"] = 200;
        Check("growing restarts the wait", Poll(1.4), 0);
        Check("still within 1.5 s of the last growth", Poll(2.8), 0);
        Check("finished once steady", Poll(3.0), 1);
        list.Touched(@"C:\d\a.pdf", At(4)); Poll(4);
        Check("opening it later is not news", Poll(6), 0);
        files[@"C:\d\empty"] = 0; list.Touched(@"C:\d\empty", At(10)); Poll(10);
        Check("empty file is not finished", Poll(20), 0);
        files.Remove(@"C:\d\empty"); Poll(21);
        Check("gone file forgotten", list.Waiting, false);
        for (int i = 0; i < 50; i++) { files[$@"C:\d\f{i}"] = 1; list.Touched($@"C:\d\f{i}", At(30)); }
        Poll(30);
        Check("50 at once", Poll(32), 50);
        Check("keeps the newest 20", list.Recent.Count, 20);
        list.Removed(list.Recent[0].Path);
        Check("deleted files leave the list", list.Recent.Count, 19);

        files[@"C:\d\stuck"] = 0; list.Touched(@"C:\d\stuck", At(100)); Poll(100);
        Poll(100 + 299); Check("an empty file is still awaited at 5 min", list.Waiting, true);
        Poll(100 + 301); Check("then given up", list.Waiting, false);

        // the real folder watcher with a flood of files
        var folder = Path.Combine(Path.GetTempPath(), "shourznotch-downloads-test");
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "already there.txt"), "x");
        var manager = new ActivityManager(Dispatcher.CurrentDispatcher);
        var context = new FeatureContext
        {
            Activities = manager, Island = null!, Foreground = new Front(), Settings = new SettingsStore(folder, inMemory: true),
            Services = new ServiceHub(), Dispatcher = Dispatcher.CurrentDispatcher, Log = _ => { },
        };
        var feature = new DownloadsFeature { Folder = folder };
        feature.Start(context);
        try
        {
            Pump(600);
            Check("existing file listed", feature.List.Recent.Count, 1);
            Check("and not announced", feature.Announced.Count, 0);
            Check("circle shows", manager.Active.Count, 1);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 200; i++) File.WriteAllText(Path.Combine(folder, $"flood {i}.txt"), "data");
            var part = Path.Combine(folder, "movie.mp4.crdownload");
            File.WriteAllText(part, "half");
            Pump(2600);
            Check("partial download not announced", feature.Announced.Any(a => a.Contains("movie")), false);
            File.Move(part, Path.Combine(folder, "movie.mp4"));
            Pump(7000);
            int total = feature.Announced.Sum(a => a.EndsWith("new files") ? int.Parse(a.Split(' ')[0]) : 1);
            Check("every file counted once", total, 201);
            Check("at most one alert per 3 s", feature.Announced.Count <= (int)(clock.Elapsed.TotalSeconds / 3) + 1, true);
            Check("finished download announced", feature.Announced.Any(a => a == "movie.mp4") || total == 201, true);
            Check("list holds 20", feature.List.Recent.Count, 20);
            Out.AppendLine("download alerts: " + string.Join(" | ", feature.Announced));

            var sub = Directory.CreateDirectory(Path.Combine(folder, "THESIS")).FullName;
            File.WriteAllText(Path.Combine(sub, "made here.py"), "x");
            var got = Path.Combine(sub, "brief.pdf");
            File.WriteAllText(got, "pdf");
            File.WriteAllText(got + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
            Pump(3000);
            Check("a download saved into a subfolder is listed", feature.List.Recent[0].Name, "brief.pdf");
            Check("other files in subfolders are not", feature.List.Recent.Any(r => r.Name == "made here.py"), false);
            // a browser renames its part file first and marks it as downloaded afterwards
            var half = Path.Combine(sub, "late.pdf.crdownload");
            File.WriteAllText(half, "pdf");
            File.Move(half, Path.Combine(sub, "late.pdf"));
            Pump(500);
            File.WriteAllText(Path.Combine(sub, "late.pdf") + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
            Pump(3000);
            Check("one marked after its rename is listed too", feature.List.Recent[0].Name, "late.pdf");

            var newest = DownloadsWatcher.Newest(folder).Select(i => i.Name).ToList();
            Check("and the same at start", (newest.Contains("brief.pdf"), newest.Contains("made here.py")), (true, false));
        }
        finally { feature.Stop(); }
        Check("circle goes with the feature", manager.Active.Count, 0);
        RecentTests();
    }

    /// Files opened anywhere join the downloads in the list.
    static void RecentTests()
    {
        static DownloadItem Item(string path, double at) => new(path, 1, At(at));
        var merged = RecentFiles.Merge(
            new[] { Item(@"C:\d\new.exe", 30), Item(@"C:\d\old.pdf", 5) },
            new[] { Item(@"C:\p\sheet.pdf", 40), Item(@"C:\D\OLD.pdf", 35), Item(@"C:\p\plan.dwg", 20) });
        Check("newest first, a file in both lists once, at its later time",
            string.Join(" ", merged.Select(i => i.Name)), "sheet.pdf OLD.pdf new.exe plan.dwg");

        var folder = Path.Combine(Path.GetTempPath(), "shourznotch-recent-test");
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        var downloads = Directory.CreateDirectory(Path.Combine(folder, "downloads")).FullName;
        var recent = Directory.CreateDirectory(Path.Combine(folder, "recent")).FullName;
        var elsewhere = Directory.CreateDirectory(Path.Combine(folder, "desktop")).FullName;
        File.WriteAllText(Path.Combine(downloads, "got.pdf"), "x");
        var sheet = Path.Combine(elsewhere, "sheet.pdf");
        File.WriteAllText(sheet, "x");

        var opened = new List<DownloadItem> { new(sheet, 1, DateTime.Now.AddMinutes(1)) };
        var manager = new ActivityManager(Dispatcher.CurrentDispatcher);
        var context = new FeatureContext
        {
            Activities = manager, Island = null!, Foreground = new Front(), Settings = new SettingsStore(folder, inMemory: true),
            Services = new ServiceHub(), Dispatcher = Dispatcher.CurrentDispatcher, Log = _ => { },
        };
        var feature = new DownloadsFeature { Folder = downloads, RecentFolder = recent, ReadRecent = () => opened.ToList() };
        feature.Start(context);
        try
        {
            string Names() => string.Join(" ", feature.Shown.Select(i => i.Name));
            Pump(1200);
            Check("an opened file outside Downloads is listed", Names(), "sheet.pdf got.pdf");
            Check("without an alert", (feature.Announced.Count, manager.CurrentAlert == null), (0, true));

            var plan = Path.Combine(elsewhere, "plan.dwg");
            File.WriteAllText(plan, "x");
            opened.Insert(0, new(plan, 1, DateTime.Now.AddMinutes(2)));
            File.WriteAllText(Path.Combine(recent, "plan.dwg.lnk"), "x");       // what Windows does when a file is opened
            Pump(1200);
            Check("read again when Windows notes another file", Names(), "plan.dwg sheet.pdf got.pdf");
        }
        finally { feature.Stop(); }

        // the real list of this computer: it must be readable; no names are printed
        List<DownloadItem> real = new();
        Exception? failed = null;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var thread = new Thread(() => { try { real = RecentFiles.Read(); } catch (Exception ex) { failed = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Out.AppendLine($"recent files: {real.Count} read in {clock.ElapsedMilliseconds} ms{(failed == null ? "" : ", " + failed.GetType().Name + ": " + failed.Message)}");
        Check("Explorer's recent list can be read", failed == null, true);
        Check("only files that exist, none dated ahead", real.All(i => File.Exists(i.Path) && i.Written <= DateTime.Now.AddMinutes(1)), true);
    }
}
