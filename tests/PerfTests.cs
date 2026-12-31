using System.Windows.Media;
using System.Windows.Media.Imaging;
using ShourZnotch.Features.Tools;

namespace ShourZnotch.Core;

static partial class LogicMain
{
    static void PerfTests()
    {
        bool revit = false;
        double memory = 60;
        int changes = 0;
        var monitor = new PerfMonitor
        {
            Watched = () => new[] { "Revit", "D5Lite" },
            AnyRunning = names => revit && names.Contains("Revit"),
            CommitPercent = () => memory,
        };
        monitor.LightChanged += _ => changes++;
        void Look() => monitor.Apply(monitor.Decide(monitor.Watched().ToList()));

        Look(); Check("normal", Decor.Light, false);
        revit = true; Look(); Check("Revit open -> light mode", Decor.Light, true);
        Check("decorations hold still", Decor.Still, true);
        Decor.SetHover(true); Check("until the pointer is on the island", Decor.Still, false);
        Decor.SetHover(false); Check("and still again after", Decor.Still, true);
        revit = false; Look(); Check("Revit closed", Decor.Light, false);
        memory = 86; Look(); Check("memory over 85% -> light mode", Decor.Light, true);
        memory = 85; Look(); Check("once on, 85% keeps it on", Decor.Light, true);
        memory = 79; Look(); Check("below 80% it goes off", Decor.Light, false);
        Check("told only on changes", changes, 4);
        Decor.SetLocked(true); Check("locked screen holds still", Decor.Still, true);
        Decor.SetLocked(false);
        Check("real memory reading is a percentage", Usage.CommitPercent() is > 1 and < 100, true);

        // clipboard: 50 entries, 20 MB
        var history = new ClipHistory();
        for (int i = 0; i < 60; i++) history.Add(new ClipEntry { Kind = ClipKind.Text, Text = "note " + i, Copied = At(i) });
        Check("keeps 50", history.Entries.Count, 50);
        var random = new Random(1);
        BitmapSource Noise(int w, int h)
        {
            var pixels = new byte[w * h * 4];
            random.NextBytes(pixels);
            var picture = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, pixels, w * 4);
            picture.Freeze();
            return picture;
        }
        for (int i = 0; i < 8; i++)          // noise does not compress: about 4 MB each
            history.Add(new ClipEntry { Kind = ClipKind.Picture, Picture = Noise(1280, 800), Fingerprint = "n" + i, Copied = At(100 + i) });
        long total = history.Entries.Sum(e => e.Bytes);
        Check("stays within 20 MB", total <= ClipHistory.Budget, true);
        Check("newest picture kept", history.Entries[0].Fingerprint, "n7");
        var kept = history.Entries[0];
        Check("pixels let go", kept.Picture == null && kept.Png != null, true);
        var back = kept.Decode();
        Check("pasted back at full size", $"{back.PixelWidth}x{back.PixelHeight}", "1280x800");
        Check("thumbnail is small", kept.Thumbnail!.PixelWidth, 96);

        SettingsPageTest();
        ProcessListTests();
    }

    /// Opens the real Settings window off screen and reads the line about ShourZnotch's own use.
    static void SettingsPageTest()
    {
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "shourznotch-settings-test");
        System.IO.Directory.CreateDirectory(folder);
        var store = new SettingsStore(folder, inMemory: true);
        var context = new FeatureContext
        {
            Activities = new ActivityManager(System.Windows.Threading.Dispatcher.CurrentDispatcher), Island = null!, Foreground = new Front(),
            Settings = store, Services = new ServiceHub(), Dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher, Log = _ => { },
        };
        var registry = new FeatureRegistry(context, store.Get<GeneralSettings>(GeneralSettings.Section));
        registry.Discover();
        var window = new SettingsWindow(context, registry, () => false, () => "Ctrl+Alt+Space")
        {
            WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, Left = -4000, Top = 0, ShowActivated = false, ShowInTaskbar = false,
        };
        window.Show();
        Pump(2600);
        var texts = Texts(window).ToList();
        var line = texts.FirstOrDefault(t => t.StartsWith("ShourZnotch is using")) ?? "(missing)";
        Check("usage line measured", line.Contains("% of the processor") && line.Contains("MB of memory"), true);
        Check("screen choice offered", texts.Contains("Screen"), true);
        Out.AppendLine("settings line (test process): " + line);
        window.Close();
    }

    static IEnumerable<string> Texts(System.Windows.DependencyObject root)
    {
        if (root is System.Windows.Controls.TextBlock t) yield return t.Text;
        foreach (var child in System.Windows.LogicalTreeHelper.GetChildren(root).OfType<System.Windows.DependencyObject>())
            foreach (var text in Texts(child)) yield return text;
    }
}


static partial class LogicMain
{
    static void ProcessListTests()
    {
        var me = System.Diagnostics.Process.GetCurrentProcess().ProcessName;
        Check("finds a running program", ProcessList.AnyRunning(new[] { "nothing-like-this", me.ToUpperInvariant() }), true);
        Check("and not a missing one", ProcessList.AnyRunning(new[] { "nothing-like-this" }), false);
    }
}
