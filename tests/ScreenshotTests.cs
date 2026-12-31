using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ShourZnotch.Features.Screenshots;

namespace ShourZnotch.Core;

/// Screenshots: always a temporary folder, never the real one; nothing reaches the real clipboard or another program.
static partial class LogicMain
{
    static partial void ScreenshotTests()
    {
        var root = Directory.CreateTempSubdirectory("shourznotch-shots-").FullName;
        var folder = Directory.CreateDirectory(Path.Combine(root, "watched")).FullName;
        var outside = Directory.CreateDirectory(Path.Combine(root, "outside")).FullName;
        string In(string name) => Path.Combine(folder, name);
        string Out_(string name) => Path.Combine(outside, name);

        var png = Encoded(new PngBitmapEncoder(), 640, 360);
        var logged = new ConcurrentQueue<string>();
        var manager = new ActivityManager(Dispatcher.CurrentDispatcher);
        var store = new SettingsStore(root, inMemory: true);
        var context = new FeatureContext
        {
            Activities = manager, Island = new FakeIsland(), Foreground = new Front(), Settings = store,
            Services = new ServiceHub(), Dispatcher = Dispatcher.CurrentDispatcher, Log = logged.Enqueue,
        };

        var told = new List<string>();
        var feature = new ScreenshotFeature { Folder = folder, Announced = p => told.Add(Path.GetFileName(p)) };
        bool Told(int count, int ms = 10000)
        {
            var clock = Stopwatch.StartNew();
            while (told.Count < count && clock.ElapsedMilliseconds < ms) Pump(50);
            return told.Count == count;
        }
        /// A new card built from whatever alert is up.
        ScreenshotView? Card() => manager.CurrentAlert?.Expanded?.Invoke() as ScreenshotView;
        Button Named(ScreenshotView card, string name) => Buttons(card).First(b => System.Windows.Automation.AutomationProperties.GetName(b) == name);
        void Press(Button b) => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

        Check("shots: found by reflection", FeatureRegistry.FeatureTypes().Contains(typeof(ScreenshotFeature)), true);
        Check("shots: Windows knows where the folder is", ScreenshotWatcher.Folder() is { } real && Path.IsPathRooted(real), true);

        // ---------- settings and sample: nothing is watched ----------
        var page = (DependencyObject)feature.CreateSettingsView(context);
        var choice = Logical<ComboBox>(page).Single();
        Check("shots: choices", string.Join(",", choice.Items.Cast<string>()), "4 seconds,6 seconds,10 seconds");
        Check("shots: 6 seconds unless told otherwise", choice.SelectedIndex, 1);
        Check("shots: settings say what is not seen", Texts(page).Contains("Works for screenshots Windows saves as files. A snip that is only copied is not seen."), true);
        var demo = feature.GetDemoScenes().First();
        Check("shots: sample scene", (demo.Name, demo.State, demo.Alert?.Expanded?.Invoke() is ScreenshotView), ("screenshot-card", IslandState.AlertExpanded, true));
        Check("shots: settings and sample watch nothing", feature.Watching, false);

        try
        {
            feature.Start(context);
            Check("shots: watching", feature.Watching, true);

            // ---------- a new file ----------
            File.WriteAllBytes(In("one.png"), png);
            Check("shots: a new file is announced", Told(1), true);
            Pump(600);
            Check("shots: once only", told.Count, 1);
            var first = manager.CurrentAlert!;
            Check("shots: the alert", (first.Key, first.Shape, first.Size, first.Priority, first.Duration),
                ("screenshot", AlertShape.Expanded, (Size?)new Size(340, 84), 40, TimeSpan.FromSeconds(6)));
            var card = Card()!;
            var thumb = (BitmapSource)((ImageBrush)Logical<System.Windows.Shapes.Rectangle>(card).Single().Fill).ImageSource;
            Check("shots: small picture, frozen", (thumb.PixelWidth, thumb.IsFrozen), (240, true));
            Check("shots: three buttons", string.Join(",", Buttons(card).Select(System.Windows.Automation.AutomationProperties.GetName).Order()),
                "Copy,Open screenshot,Show in folder");
            card.Measure(new Size(371, 84)); card.Arrange(new Rect(0, 0, 371, 84));
            var main = Named(card, "Open screenshot");
            Check("shots: room for the words beside the buttons", main.ActualWidth >= 200 && main.ActualHeight <= 84, true);

            File.Move(In("one.png"), Out_("one.png"));
            File.Move(Out_("one.png"), In("one.png"));
            Pump(700);
            Check("shots: the same file reported twice is shown once", told.Count, 1);

            // ---------- what is left alone ----------
            File.WriteAllText(In("notes.txt"), "not a picture");
            File.WriteAllBytes(Out_("old.png"), png);
            File.SetLastWriteTimeUtc(Out_("old.png"), DateTime.UtcNow.AddMinutes(-5));
            File.Move(Out_("old.png"), In("old.png"));             // as a synced old file arrives
            Pump(900);
            Check("shots: .txt and an old file are ignored", told.Count, 1);

            // ---------- the second replaces the first ----------
            File.WriteAllBytes(In("two.png"), png);
            Check("shots: and the watcher was alive all along", Told(2), true);
            Check("shots: a second shot replaces the card", !ReferenceEquals(manager.CurrentAlert, first) && Card()!.Shot.Path == In("two.png"), true);
            manager.Dismiss("screenshot");
            Check("shots: nothing is queued behind it", manager.CurrentAlert == null, true);

            // ---------- renamed into place, jpg, capitals ----------
            File.WriteAllBytes(In("three.tmp"), png);
            File.Move(In("three.tmp"), In("three.PNG"));
            Check("shots: renamed into place", Told(3) && told[2] == "three.PNG", true);
            File.WriteAllBytes(In("four.jpg"), Encoded(new JpegBitmapEncoder(), 300, 200));
            Check("shots: jpg", Told(4) && told[3] == "four.jpg", true);

            // ---------- still being written ----------
            using (var held = new FileStream(In("locked.png"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                held.Write(png); held.Flush();
                Pump(800);
                Check("shots: a locked file waits", told.Count, 4);
            }
            Check("shots: then shows", Told(5) && told[4] == "locked.png", true);

            // a slow older file must not push out a newer one
            using (var held = new FileStream(In("slow.png"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                held.Write(png); held.Flush();
                Pump(200);
                File.WriteAllBytes(In("quick.png"), png);
                Check("shots: the newer one shows", Told(6) && told[5] == "quick.png", true);
            }
            Pump(700);
            Check("shots: the slow older one does not replace it", (told.Count, Card()!.Shot.Path), (6, In("quick.png")));

            using (var held = new FileStream(In("stuck.png"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                held.Write(png); held.Flush();
                Pump(5700);
            }
            Pump(600);
            Check("shots: given up after 5 s", (told.Count, logged.Count(l => l.Contains("left alone"))), (6, 1));

            // ---------- the card's buttons ----------
            var started = new List<ProcessStartInfo>();
            var copied = new List<DataObject>();
            feature.Launch = started.Add;
            feature.ToClipboard = copied.Add;

            File.WriteAllBytes(In("five.png"), png);
            Told(7);
            card = Card()!;
            var copy = Named(card, "Copy");
            Press(copy);
            for (int i = 0; i < 60 && copied.Count == 0; i++) Pump(50);
            Check("shots: copy takes the full picture", copied.Count == 1 ? copied[0].GetImage()?.PixelWidth : 0, 640);
            Check("shots: and the file", copied.Count == 1 ? Dropped(copied[0]) : "", In("five.png"));
            Check("shots: and the png as it was saved",
                copied.Count == 1 && copied[0].GetData("PNG", false) is MemoryStream raw && raw.ToArray().SequenceEqual(png), true);
            Check("shots: copy says so and keeps the card", (((TextBlock)copy.Content).Text, manager.CurrentAlert != null), ("Copied", true));
            Press(Named(card, "Open screenshot"));
            Check("shots: click opens the file", started.Count == 1 && started[0].FileName == In("five.png") && started[0].UseShellExecute, true);
            Check("shots: and puts the card away", manager.CurrentAlert == null, true);

            File.WriteAllBytes(In("six.png"), png);
            Told(8);
            Press(Named(Card()!, "Show in folder"));
            Check("shots: show in folder", started.Count == 2 ? (started[1].FileName, started[1].Arguments) : ("", ""),
                ("explorer.exe", $"/select,\"{In("six.png")}\""));
            Check("shots: and puts the card away too", manager.CurrentAlert == null, true);

            // ---------- drag ----------
            var dragged = new List<string>();
            var answer = DragDropEffects.None;
            Action during = () => { };
            feature.Drag = (_, data) => { dragged.Add(Dropped(data)); during(); return answer; };

            File.WriteAllBytes(In("seven.png"), png);
            Told(9);
            card = Card()!;
            var seven = card.Shot;
            feature.DragOut(card, seven);
            Check("shots: the drag carries the file", dragged.LastOrDefault(), In("seven.png"));
            Check("shots: dropped nowhere, the card stays", manager.CurrentAlert != null, true);
            answer = DragDropEffects.Copy;
            feature.DragOut(card, seven);
            Check("shots: dropped somewhere, the card goes", manager.CurrentAlert == null, true);

            File.WriteAllBytes(In("eight.png"), png);
            Told(10);
            feature.DragOut(card, seven);
            Check("shots: an older drag does not close a newer card", Card()?.Shot.Path, In("eight.png"));
            during = () => manager.Dismiss("screenshot");           // the card's time runs out mid drag
            card = Card()!;
            feature.DragOut(card, card.Shot);
            Check("shots: the card may end during the drag", (dragged.Last(), manager.CurrentAlert == null), (In("eight.png"), true));
            int drags = dragged.Count;
            File.Delete(In("seven.png"));
            feature.DragOut(card, seven);
            Check("shots: a deleted file is not dragged", dragged.Count, drags);

            // ---------- how long, and letting go of the picture ----------
            choice.SelectedIndex = 2;
            File.WriteAllBytes(In("nine.png"), png);
            Told(11);
            Check("shots: 10 seconds when chosen", manager.CurrentAlert?.Duration, TimeSpan.FromSeconds(10));
            store.Get<ScreenshotSettings>(ScreenshotFeature.Section).Seconds = 999;
            File.WriteAllBytes(In("ten.png"), png);
            Told(12);
            Check("shots: a nonsense setting means 6", manager.CurrentAlert?.Duration, TimeSpan.FromSeconds(6));
            // this card is only ever touched inside the helper: a reference left in this long method would hold it
            File.WriteAllBytes(In("weighed.png"), png);
            Told(13);
            var weak = PictureOnCard(manager);
            manager.Dismiss("screenshot");
            for (int i = 0; i < 3; i++) { Pump(50); GC.Collect(); GC.WaitForPendingFinalizers(); }
            Check("shots: the picture is let go with the card", weak.IsAlive, false);

            // ---------- stop ----------
            File.WriteAllBytes(In("eleven.png"), png);
            Told(14);
            using (var held = new FileStream(In("pending.png"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                held.Write(png); held.Flush();
                Pump(300);
                feature.Stop();
                Check("shots: stop leaves no watcher and no card", (feature.Watching, manager.CurrentAlert == null), (false, true));
            }
            File.WriteAllBytes(In("after.png"), png);
            Pump(900);
            Check("shots: nothing after stop, not even a file that was waiting", told.Count, 14);

            feature.Start(context);
            File.WriteAllBytes(In("again.png"), png);
            Check("shots: works when started again", Told(15) && manager.CurrentAlert != null, true);
        }
        finally { feature.Stop(); }

        // ---------- no folder ----------
        var lines = logged.Count;
        var lost = new ScreenshotFeature { Folder = Path.Combine(root, "not there") };
        lost.Start(context); lost.Stop(); lost.Start(context);
        Check("shots: a missing folder does nothing", lost.Watching, false);
        Check("shots: and is logged once", logged.Count - lines, 1);
        lost.Stop();
        Check("shots: no file names in the log", logged.Any(l => l.Contains(".png")), false);

        try { Directory.Delete(root, true); } catch (IOException) { }
    }

    static byte[] Encoded(BitmapEncoder encoder, int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = (byte)(i % 251);
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, width * 4)));
        using var bytes = new MemoryStream();
        encoder.Save(bytes);
        return bytes.ToArray();
    }

    static string Dropped(DataObject data) => data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } paths ? paths[0] : "";

    static IEnumerable<T> Logical<T>(object root)
    {
        if (root is T hit) yield return hit;
        if (root is Decorator { Child: { } child }) { foreach (var x in Logical<T>(child)) yield return x; yield break; }
        if (root is ContentControl { Content: DependencyObject content }) { foreach (var x in Logical<T>(content)) yield return x; yield break; }
        if (root is DependencyObject d)
            foreach (var next in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>())
                foreach (var x in Logical<T>(next)) yield return x;
    }

    static IEnumerable<Button> Buttons(object root) => Logical<Button>(root);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference PictureOnCard(ActivityManager manager) =>
        new(((ScreenshotView)manager.CurrentAlert!.Expanded!()).Shot.Picture);
}
