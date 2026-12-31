using System.IO;
using System.Windows;
using System.Windows.Threading;
using ShourZnotch.Features.Audio;
using ShourZnotch.Features.Computer;
using ShourZnotch.Features.Studio;

namespace ShourZnotch.Core;

static partial class LogicMain
{
    static void RevitAskTests()
    {
        var folder = Path.Combine(Path.GetTempPath(), "shourznotch-revit-test");
        Directory.CreateDirectory(folder);
        var manager = new ActivityManager(Dispatcher.CurrentDispatcher);
        var island = new FakeIsland();
        var front = new Front { ProcessName = "chrome" };
        var context = new FeatureContext
        {
            Activities = manager, Island = island, Foreground = front, Settings = new SettingsStore(folder, inMemory: true),
            Services = new ServiceHub(), Dispatcher = Dispatcher.CurrentDispatcher, Log = _ => { },
        };
        nint dialog = 0, went = 0;
        var feature = new RevitAskFeature { Find = _ => dialog, Go = d => { went = d; return true; } };
        feature.Start(context);
        try
        {
            bool Key() => island.Marks.ContainsKey("revit-ask");
            bool Untouched() => manager.Active.Count == 0 && manager.CurrentAlert == null;
            feature.Check();
            Check("no dialog: no key", Key(), false);

            dialog = 11;
            feature.Check();
            Check("dialog while in Chrome: a key, and nothing takes the island over", (Key(), Untouched()), (true, true));
            island.Marks["revit-ask"].Clicked!();
            Check("a click goes to the dialog", went, (nint)11);

            front.Set("Revit");
            Check("in Revit no key", Key(), false);
            front.Set("chrome");
            Check("back when you leave without answering", Key(), true);

            dialog = 0;
            feature.Check();
            Check("answered: gone", Key(), false);
            dialog = 12;
            feature.Check();
        }
        finally { feature.Stop(); }
        Check("stopped: no key left", island.Marks.Count, 0);
        MarkTests(context, island);
    }

    /// Caps Lock and the charger, and the marks on the island itself.
    static void MarkTests(FeatureContext context, FakeIsland island)
    {
        var caps = new KeysFeature();
        bool on = true;
        caps.Caps = () => on;
        caps.Start(context);
        try
        {
            caps.Poll(); Pump(50);
            Check("Caps Lock on already at start: a C", island.Marks.TryGetValue("caps-lock", out var c) ? c.Text : "", "C");
            Check("and no alert", context.Activities.CurrentAlert == null, true);
            on = false; caps.Poll(); Pump(50);
            Check("off: the C goes", island.Marks.ContainsKey("caps-lock"), false);
            on = true; context.Settings.Get<KeysSettings>(KeysSettings.Section).CapsLock = false; caps.Poll(); Pump(50);
            Check("switched off in Settings: no C", island.Marks.ContainsKey("caps-lock"), false);
        }
        finally { caps.Stop(); }

        var power = new PowerFeature();
        power.Start(context);
        try
        {
            power.Source(true);
            Check("charger in: a bolt, no alert", (island.Marks.ContainsKey("charging"), context.Activities.CurrentAlert == null), (true, true));
            Pump(5600);
            Check("for a moment only", island.Marks.ContainsKey("charging"), false);
            power.Source(true); power.Source(false);
            Check("charger out: nothing", island.Marks.ContainsKey("charging"), false);
        }
        finally { power.Stop(); }

        // on the island: where a clickable mark is, and that it keeps hover from opening the island
        var surface = new IslandSurface();
        var manager = new ActivityManager(Dispatcher.CurrentDispatcher);
        var controller = new IslandController(surface, manager, new SettingsStore(Path.GetTempPath(), inMemory: true), Dispatcher.CurrentDispatcher);
        var song = new Act("music", 60);
        manager.Register(song); song.On(true);
        controller.Update(); surface.Settle();
        int clicks = 0;
        controller.SetMark("charging", new IslandMark("\uE945", System.Windows.Media.Colors.Green));
        controller.SetMark("revit-ask", new IslandMark("\uE8D7", System.Windows.Media.Colors.Blue, () => clicks++, 0));
        controller.SetMark("caps-lock", new IslandMark("C", System.Windows.Media.Colors.Green));
        surface.Settle();
        double cx = Metrics.WindowWidth / 2, y = surface.BodyBounds.Top + surface.BodyBounds.Height / 2;
        surface.MarkAt(new Point(cx - 34, y))?.Invoke();
        Check("the key takes the first spot, also over music", clicks, 1);
        Check("a plain mark and the rest of the pill take no mark click", (surface.MarkAt(new Point(cx - 56, y)) == null, surface.MarkAt(new Point(cx + 20, y)) == null), (true, true));
        controller.PointerOnMark(true); controller.PointerOver(null); Pump(600);
        Check("resting on the key does not open the island", controller.State, IslandState.Compact);
        controller.PointerOnMark(false); Pump(600);
        Check("moving off it does", controller.State, IslandState.Expanded);
        controller.Collapse(); controller.PointerAway(TimeSpan.FromSeconds(3)); Pump(100);
        controller.PointerOnMark(true); controller.PointerOver(null);
        controller.ClickMark(() => controller.SetMark("revit-ask", null));       // going to Revit takes the key away
        controller.PointerOnMark(false); Pump(600);
        Check("after clicking the key the island stays shut", controller.State, IslandState.Compact);

        // the capsule takes turns
        controller.ShowBeside(new SideNote("\uE88E", "Stick"));
        controller.ShowBeside(new SideNote("\uE995", Level: 0.5)); Pump(1900);
        Check("a name comes back after the volume", surface.BesideShowing, true);
        controller.ShowBeside(null);

        // the time beside a song
        controller.Collapse(); controller.PointerAway(TimeSpan.FromSeconds(3)); surface.Settle();
        y = surface.BodyBounds.Top + surface.BodyBounds.Height / 2;
        Check("no time on a pill that does not keep it", surface.TimeAt(new Point(cx - 80, y)) == null, true);
        song.On(false); controller.Update();
        var playing = new Act("playing", 60) { Keeps = true };
        manager.Register(playing); playing.On(true);
        controller.SetMark("revit-ask", new IslandMark("\uE8D7", System.Windows.Media.Colors.Blue, () => clicks++, 0));
        controller.Update(); surface.Settle();
        y = surface.BodyBounds.Top + surface.BodyBounds.Height / 2;
        double level = surface.TimeTop;
        surface.TimeAt(new Point(cx - 80, y))?.Invoke();
        Check("pressing the time beside a song opens the panel", controller.State, IslandState.Panel);
        Check("the time fades where it was, it does not ride down the card", surface.TimeTop, level);
        controller.Collapse(); surface.Settle();
        clicks = 0;
        surface.MarkAt(new Point(cx - 30, y))?.Invoke();
        Check("the marks stand just after it", clicks, 1);

        // the capsule beside the island: volume, and it takes nothing over
        new VolumeFeature().Show(context, 0.4, false);
        Check("volume: beside the island, no alert", (island.Beside?.Level, island.Beside?.Text, context.Activities.CurrentAlert == null), ((double?)0.4, (string?)null, true));
        Check("colour: white fill, blue when full, red when muted",
            (Colour(0.62, false), Colour(1, false), Colour(0.62, true), Colour(1, true)), ("-", Theme.Blue.ToString(), Theme.Red.ToString(), Theme.Red.ToString()));

        controller.Collapse(); surface.Settle();
        controller.ShowBeside(new SideNote("\uE995", Level: 0.4));
        Check("it shows", surface.BesideShowing, true);
        controller.OpenPanel(); surface.Settle();
        Check("not beside the open panel, which has no room for it", surface.BesideShowing, false);
        controller.Collapse(); surface.Settle();
        controller.ShowBeside(new SideNote("\uE995", Level: 0.4)); Pump(1900);
        Check("and it goes by itself", surface.BesideShowing, false);

        UsbTests(context, island);
    }

    static string Colour(double level, bool muted)
    {
        var capsule = new SideCapsule();
        capsule.Show(new SideNote("x", Level: level, Muted: muted), true);
        return (capsule.Whole as System.Windows.Media.SolidColorBrush)?.Color.ToString() ?? "-";
    }

    static void UsbTests(FeatureContext context, FakeIsland island)
    {
        var usb = new UsbFeature();
        var now = new DateTime(2026, 12, 23, 21, 0, 0);
        string Said(string name, bool initial, double after)
        {
            island.Beside = null;
            usb.Say(context, name, initial, now.AddSeconds(after));
            return island.Beside?.Text ?? "";
        }
        Check("USB: what was plugged in at start is not news", Said("SanDisk Ultra", true, 0), "");
        Check("a new device is named", Said("SanDisk Ultra", false, 20), "SanDisk Ultra");
        Check("and no alert", context.Activities.CurrentAlert == null, true);
        Check("the same one again at once is not", Said("SanDisk Ultra", false, 25), "");
        Check("later it is", Said("SanDisk Ultra", false, 60), "SanDisk Ultra");
        usb.Resumed(now.AddSeconds(100));
        Check("nothing just after sleep", Said("Phone", false, 105), "");
        Check("the device's own name wins", UsbNames.Pick("SanDisk Ultra", "USB Input Device"), "SanDisk Ultra");
        Check("underscores read as spaces", UsbNames.Pick("Wireless_Device", "x"), "Wireless Device");
        Check("with no name at all", UsbNames.Pick(null, ""), "USB device");
    }
}
