using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ShourZnotch.Features.Tools;

namespace ShourZnotch.Core;

/// Clipboard search and pins. Never touches the real clipboard, and writes only into temporary folders.
static partial class LogicMain
{
    static ClipEntry ClipText(string text) => new() { Kind = ClipKind.Text, Text = text, Copied = DateTime.Now };
    static ClipEntry ClipFiles(params string[] files) => new() { Kind = ClipKind.Files, Files = files, Copied = DateTime.Now };

    static ClipEntry ClipPicture(int seed, int w = 64, int h = 48)
    {
        var pixels = new byte[w * h * 4];
        new Random(seed).NextBytes(pixels);             // noise does not compress
        var picture = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, pixels, w * 4);
        picture.Freeze();
        return new ClipEntry { Kind = ClipKind.Picture, Picture = picture, Fingerprint = "p" + seed, Copied = DateTime.Now };
    }

    static string ClipNames(IEnumerable<ClipEntry> entries) => string.Join(",", entries.Select(e =>
        e.Kind == ClipKind.Text ? e.Text : e.Kind == ClipKind.Files ? "files" : "picture"));

    static partial void ClipTests()
    {
        ClipSearchTests();
        ClipPageTests();
        ClipPinTests();
        ClipFileTests();
        ClipFeatureTests();
    }

    static void ClipSearchTests()
    {
        var history = new ClipHistory();
        history.Add(ClipText("The Atrium section"));
        history.Add(ClipFiles(@"C:\Samples\Atrium view 03.png", @"C:\Samples\Notes.pdf"));
        history.Add(ClipPicture(1));
        string Found(string query) => ClipNames(history.Find(query));

        Check("search: nothing typed shows all", Found("  "), "picture,files,The Atrium section");
        Check("search: a word, any case", Found("ATRIUM"), "files,The Atrium section");
        Check("search: every word must match", Found("atrium section"), "The Atrium section");
        Check("search: words may be in different files", Found("pdf atrium"), "files");
        Check("search: file names, not folders", Found("samples"), "");
        Check("search: \"picture\" finds pictures", Found("Picture"), "picture");
        Check("search: none", Found("zebra"), "");
    }

    static void ClipPageTests()
    {
        var history = new ClipHistory();
        history.Add(ClipText("alpha one"));
        history.Add(ClipText("beta two"));
        history.Add(ClipText("alpha three"));
        var used = new List<string>();
        var page = new ClipboardPage(history, e => used.Add(e.Text));

        var box = Under<TextBox>(page).Single();
        List<Button> Named(params string[] names) =>
            Under<Button>(page).Where(b => names.Contains(AutomationProperties.GetName(b))).ToList();
        int Rows() => Named("Paste text").Count;
        string Message() => Under<TextBlock>(page).FirstOrDefault(t => t.Text is "Nothing found" or "Nothing copied yet" && t.Visibility == Visibility.Visible)?.Text ?? "";
        void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        using var source = new HwndSource(new HwndSourceParameters("clip test") { Width = 1, Height = 1, WindowStyle = 0 });
        void Enter() => box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });

        Check("page: the box is named Search", AutomationProperties.GetName(box), "Search");
        box.Text = "alpha";
        Check("page: filters as you type", Rows(), 2);
        Enter();
        Check("page: Enter pastes the first match", string.Join(",", used), "alpha three");
        box.Text = "zebra";
        Check("page: nothing found", (Rows(), Message()), (0, "Nothing found"));
        Enter();
        Check("page: Enter with no match does nothing", used.Count, 1);

        page.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        Check("page: the search is cleared when shown", (box.Text, Rows()), ("", 3));
        box.Text = "beta";
        page.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        page.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        Check("page: and when shown again", (box.Text, Rows()), ("", 3));

        // the pin sits beside the row, not in it
        Check("page: a pin beside each row", Named("Pin").Count, 3);
        Check("page: no button inside a row's button", Named("Paste text").Any(row => Under<Button>(row.Content).Any()), false);
        Click(Named("Pin").Last());
        Check("page: pinned goes first", ClipNames(history.Entries), "alpha one,alpha three,beta two");
        Check("page: and pressing the pin pastes nothing", used.Count, 1);
        Check("page: it now says Unpin", (Named("Unpin").Count, Named("Pin").Count), (1, 2));
        history.Clear();
        Check("page: only pins left, no Hold to clear", Named("Hold to clear").Single().Visibility, Visibility.Collapsed);
        Click(Named("Unpin").Single());
        Check("page: unpinned again", (Named("Pin").Count, Named("Hold to clear").Single().Visibility), (1, Visibility.Visible));
        history.Clear();
        Check("page: empty", Message(), "Nothing copied yet");

        for (int i = 0; i <= ClipHistory.PinLimit; i++) history.Add(ClipText("n" + i));
        foreach (var entry in history.Entries.Take(ClipHistory.PinLimit).ToList()) history.Pin(entry);
        Click(Named("Pin").Single());
        Check("page: a refused pin says why",
            Under<TextBlock>(page).Any(t => t.Text == "Only 20 items can be pinned" && t.Visibility == Visibility.Visible), true);
        page.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));

        // laid out: the box reaches over the rounded ends, and the writing stays where it was
        var view = (Border)((Grid)box.Parent).Parent;
        page.Measure(new Size(520, 200)); page.Arrange(new Rect(0, 0, 520, 200));
        box.Text = "x";
        page.UpdateLayout();
        Check("page: a click anywhere in the box lands in it", box.ActualWidth, view.ActualWidth);
        double at = box.TranslatePoint(box.GetRectFromCharacterIndex(0).TopLeft, view).X;
        Check("page: writing starts where the hint does", at >= 14 && at <= 18, true);
        Check("page: the box takes the room left of the chip", view.ActualWidth > 250, true);
    }

    static void ClipPinTests()
    {
        var history = new ClipHistory();
        int saves = 0;
        history.PinsChanged += () => saves++;
        for (int i = 0; i < 25; i++) history.Add(ClipText("pin" + i));
        var refused = history.Entries.Reverse().Select(history.Pin).Where(why => why != null).ToList();
        Check("pins: 20 at most", (history.Entries.Count(e => e.Pinned), refused.Count, refused[0]), (20, 5, "Only 20 items can be pinned"));
        Check("pins: saved when pinned", saves, 20);
        Check("pins: they come first", history.Entries.Take(20).All(e => e.Pinned), true);

        for (int i = 0; i < 60; i++) history.Add(ClipText("more" + i));
        Check("pins: not counted in the 50", (history.Entries.Count, history.Entries.Count(e => e.Pinned)), (70, 20));
        Check("pins: a new copy goes under them", history.Entries[20].Text, "more59");

        var fifth = history.Entries[5];
        var later = new ClipEntry { Kind = ClipKind.Text, Text = fifth.Text, Copied = DateTime.Now.AddMinutes(1) };
        history.Add(later);
        Check("pins: copied again, still pinned, once, in place",
            (history.Entries.Count(e => e.Text == fifth.Text), ReferenceEquals(history.Entries[5], fifth), fifth.Pinned, fifth.Copied == later.Copied),
            (1, true, true, true));
        history.Add(fifth);         // what using it does
        Check("pins: used, stays where it is", (ReferenceEquals(history.Entries[5], fifth), history.Entries.Count, saves), (true, 70, 20));

        history.Unpin(fifth);
        Check("pins: unpinned goes to the top of the rest", (fifth.Pinned, ReferenceEquals(history.Entries[19], fifth), saves), (false, true, 21));
        Check("pins: and the 50 still holds", history.Entries.Count(e => !e.Pinned), 50);

        history.Clear();
        Check("pins: clearing keeps them", (history.Entries.Count, history.Entries.All(e => e.Pinned)), (19, true));
        history.Forget();
        Check("pins: stopping forgets all", (history.Entries.Count, saves), (0, 21));

        // 20 MB of pins, and 20 MB of the rest
        var big = new ClipHistory();
        string? why = null;
        int pinned = 0;
        for (int i = 0; i < 10 && why == null; i++)
        {
            big.Add(ClipPicture(100 + i, 1280, 800));
            why = big.Pin(big.Entries.First(e => !e.Pinned));
            if (why == null) pinned++;
        }
        Check("pins: 20 MB at most", (why, pinned > 1, big.Entries.Where(e => e.Pinned).Sum(e => e.Bytes) <= ClipHistory.PinBudget),
            ("Pins are full (20 MB)", true, true));
        Check("pins: the refused one is not pinned", big.Entries.Count(e => e.Pinned), pinned);

        // a full load of pins goes to disk and comes back
        var folder = Directory.CreateTempSubdirectory("shourznotch-pins-").FullName;
        var log = new List<string>();
        var full = big.Entries.Where(e => e.Pinned).ToList();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        new PinFile(folder, log.Add).Save(full.Select(e => e.ToSaved()).ToList());
        long saved = clock.ElapsedMilliseconds;
        var back = new PinFile(folder, log.Add).Load();
        Out.AppendLine($"pins: {full.Sum(e => e.Bytes) / 1048576.0:F1} MB saved in {saved} ms, loaded in {clock.ElapsedMilliseconds - saved} ms");
        Check("pins: a full load saves and loads", (back.Count, log.Count), (pinned, 0));
        Check("pins: pictures unchanged", back.Select((e, i) => e.Png!.SequenceEqual(full[i].Png!)).All(same => same), true);
        Check("pins: well inside the time Stop waits", saved < ClipboardFeature.FileWait / 2, true);
        Directory.Delete(folder, true);

        for (int i = 0; i < 8; i++) big.Add(ClipPicture(200 + i, 1280, 800));
        Check("pins: they outlast the 20 MB limit", big.Entries.Count(e => e.Pinned), pinned);
        Check("pins: which still holds for the rest", big.Entries.Where(e => !e.Pinned).Sum(e => e.Bytes) <= ClipHistory.Budget, true);
    }

    static void ClipFileTests()
    {
        var folder = Directory.CreateTempSubdirectory("shourznotch-pins-").FullName;
        var path = Path.Combine(folder, PinFile.Name);
        var log = new List<string>();
        var file = new PinFile(folder, log.Add);

        var history = new ClipHistory();
        history.Add(ClipText("never pinned QQQ"));
        history.Add(ClipPicture(7));
        history.Add(ClipFiles(@"C:\Samples\Plan SECRETNAME.pdf"));
        history.Add(ClipText("very private words"));
        foreach (var entry in history.Entries.Take(3).Reverse().ToList()) history.Pin(entry);
        List<SavedPin> Pins() => history.Entries.Where(e => e.Pinned).Select(e => e.ToSaved()).ToList();
        file.Save(Pins());

        var bytes = File.ReadAllBytes(path);
        bool Holds(byte[] all, string text) => new[] { Encoding.UTF8, Encoding.Unicode }.Any(e => all.AsSpan().IndexOf(e.GetBytes(text)) >= 0);
        Check("file: a pin's words are not readable in it", Holds(bytes, "very private words") || Holds(bytes, "SECRETNAME"), false);
        var opened = ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);
        Check("file: this account can open it", (Holds(opened, "very private words"), Holds(opened, "SECRETNAME")), (true, true));
        Check("file: what is not pinned is never written", Holds(opened, "QQQ"), false);
        Check("file: no temporary file left", File.Exists(path + ".tmp"), false);

        var back = new PinFile(folder, log.Add).Load();
        Check("file: loaded in the same order", ClipNames(back), "very private words,files,picture");
        Check("file: still pinned", back.All(e => e.Pinned), true);
        Check("file: files come back", back[1].Files.Single(), @"C:\Samples\Plan SECRETNAME.pdf");
        var picture = back[2];
        Check("file: picture comes back", (picture.Width, picture.Height, picture.Thumbnail != null, picture.Decode().PixelWidth), (64, 48, true, 64));
        Check("file: and is still known as the same one", picture.SameAs(history.Entries.First(e => e.Kind == ClipKind.Picture)), true);
        Check("file: nothing to report", log.Count, 0);

        // damaged: set aside, and nothing of it in the log
        File.WriteAllBytes(path, Encoding.UTF8.GetBytes("very private words, not encrypted"));
        Check("damaged: nothing loaded", new PinFile(folder, log.Add).Load().Count, 0);
        Check("damaged: set aside", (File.Exists(path), File.Exists(path + ".bad")), (false, true));
        Check("damaged: logged without content", (log.Count, log[0].Contains("private")), (1, false));
        File.WriteAllBytes(path, ProtectedData.Protect(Encoding.UTF8.GetBytes("[{\"Kind\":1,\"Text\":\"very private words\"}]"), null, DataProtectionScope.CurrentUser));
        Check("damaged: an entry with parts missing", (new PinFile(folder, log.Add).Load().Count, File.Exists(path), log.Count), (0, false, 2));

        // a file that cannot be read is never written over
        file.Save(Pins());
        var before = File.ReadAllBytes(path);
        var blocked = new PinFile(folder, log.Add);
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            Check("locked: nothing loaded", blocked.Load().Count, 0);
        blocked.Save(new[] { ClipText("newer").ToSaved() });
        blocked.Save(Array.Empty<SavedPin>());
        Check("locked: left as it was", File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(before), true);

        file.Save(Array.Empty<SavedPin>());
        Check("file: no pins, no file", File.Exists(path), false);
        file.Save(Pins());
        file.Delete();
        Check("file: deleting takes the set-aside one too", Directory.GetFiles(folder).Length, 0);
        Directory.Delete(folder, true);
    }

    static void ClipFeatureTests()
    {
        var folder = Directory.CreateTempSubdirectory("shourznotch-pins-").FullName;
        var path = Path.Combine(folder, PinFile.Name);
        var log = new List<string>();
        var store = new SettingsStore(folder, inMemory: true);
        var island = new FakeIsland();          // no window handle: the real clipboard is never watched
        var context = new FeatureContext
        {
            Activities = new ActivityManager(Dispatcher.CurrentDispatcher), Island = island, Foreground = new Front(),
            Settings = store, Services = new ServiceHub(), Dispatcher = Dispatcher.CurrentDispatcher, Log = log.Add,
        };
        ClipboardFeature Started()
        {
            var feature = new ClipboardFeature();
            feature.Start(context);
            for (int i = 0; i < 200 && !feature.Restored; i++) Pump(10);
            return feature;
        }
        void Written(ClipboardFeature feature) => feature.Files.Wait(ClipboardFeature.FileWait);

        var one = Started();
        Check("feature: keeping pins is on unless told otherwise", store.Get<ClipboardSettings>("clipboard").KeepPins, true);
        one.History.Add(ClipText("unpinned"));
        one.History.Add(ClipText("keep me"));
        Written(one);
        Check("feature: copying writes nothing", File.Exists(path), false);
        one.History.Pin(one.History.Entries[0]);
        one.Stop();
        Check("feature: stopping clears memory and keeps the file", (one.History.Entries.Count, File.Exists(path)), (0, true));
        one.Stop();

        var two = Started();
        Check("feature: the pin is back after a restart", (ClipNames(two.History.Entries), two.History.Entries.FirstOrDefault()?.Pinned), ("keep me", (bool?)true));
        two.Stop();
        two.Start(context);
        two.Stop();             // before the file has been read
        Pump(100);
        Check("feature: stopped while loading, the file stays", (two.History.Entries.Count, File.Exists(path)), (0, true));

        var early = new ClipboardFeature();
        early.Start(context);
        early.History.Add(ClipText("early"));
        early.History.Pin(early.History.Entries[0]);
        for (int i = 0; i < 200 && !early.Restored; i++) Pump(10);
        early.Stop();
        var three = Started();
        Check("feature: a pin made while loading does not write over the old ones", ClipNames(three.History.Entries), "early,keep me");

        three.SetKeepPins(context, false);
        Written(three);
        Check("feature: switched off, no file", (File.Exists(path), three.History.Entries.Count), (false, 2));
        three.History.Unpin(three.History.Entries[0]);
        Written(three);
        Check("feature: and none while off", File.Exists(path), false);
        three.SetKeepPins(context, true);
        Written(three);
        Check("feature: switched on, saved at once", File.Exists(path), true);
        // several changes one straight after another: the last one is what ends up on disk
        foreach (var entry in three.History.Entries.ToList()) three.History.Pin(entry);
        foreach (var entry in three.History.Entries.ToList()) three.History.Unpin(entry);
        three.History.Pin(three.History.Entries[0]);
        string last = ClipNames(three.History.Entries.Where(e => e.Pinned));
        three.Stop();
        Check("feature: quick changes, the last one is saved", ClipNames(new PinFile(folder, log.Add).Load()), last);

        three.SetKeepPins(context, false);      // the feature is not running
        Written(three);
        Check("feature: switching off while stopped deletes the file", File.Exists(path), false);

        File.WriteAllText(path, "left over");
        var four = Started();
        Written(four);
        Check("feature: off at the start, a left-over file goes", File.Exists(path), false);
        four.History.Add(ClipText("x"));
        four.History.Pin(four.History.Entries[0]);
        four.Stop();
        Check("feature: off means no file", File.Exists(path), false);
        Check("feature: nothing went wrong on the way", log.Any(l => l.Contains("Exception") || l.Contains("pins", StringComparison.OrdinalIgnoreCase)), false);
        Directory.Delete(folder, true);
    }
}
