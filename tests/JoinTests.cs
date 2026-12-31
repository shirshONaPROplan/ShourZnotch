using ShourZnotch.Features.Studio;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ShourZnotch.Features.Audio;
using ShourZnotch.Features.Screenshots;
using ShourZnotch.Features.Tools;

namespace ShourZnotch.Core;

/// Where the new features meet: volume keys and the capsule, the screenshot card, the clipboard page.
static partial class LogicMain
{
    /// An activity with the widest pill any feature asks for (the timer past ten hours).
    sealed class Broad : LiveActivity
    {
        public Broad() : base("broad", "broad", 50) { }
        public override Size CompactSize => new(274, Metrics.CompactHeight);
        public override FrameworkElement CreateView(ViewSlot slot) => new Border { Width = 10, Height = 10 };
    }

    static bool TakesKey(IslandState state) =>
        new KeyGate().Decide(KeyGate.Up, true, 0, new GateFlags(true, true, -1, false, state)).Swallow;

    static partial void JoinTests()
    {
        RoomForCapsuleTests();
        VolumeOverCardTests();
        SearchBoxTests();
        GlassTests();
        CheerTests();
        var sleeper = new ClaudeActivity(() => false);
        sleeper.Show(true, Array.Empty<SessionRow>());
        var bubble = sleeper.CreateView(ViewSlot.Minimal);
        var card = sleeper.CreateView(ViewSlot.Expanded);
        Check("claude idle: the mascot waits in a bubble that gives way to anything else",
            (sleeper.IsActive, sleeper.Priority, sleeper.CircleWidth, Logical<System.Windows.Controls.Image>(bubble).Count() > 0, Texts(card).Contains("Claude is resting")),
            (true, 5, 0.0, true, true));
        var t0 = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var guess = new ClaudeSession { Id = "g", Started = t0, LastSeen = t0 };
        bool once = ClaudeSessions.Believed(guess, t0);
        guess.LastSeen = t0.AddSeconds(5);
        Check("claude guess: one write is not work, steady writing is, and silence ends it",
            (once, ClaudeSessions.Believed(guess, t0.AddSeconds(6)), ClaudeSessions.Believed(guess, t0.AddSeconds(60))), (false, true, false));
        var room = new IslandSurface();
        room.Apply(new SurfaceState { State = IslandState.Idle, Look = IslandLook.Pill, Right = new Drawn() });
        room.Settle();
        room.SetBeside(new SideNote("x", "USB drive"));
        room.Settle();
        Check("claude pill: draws back in for a message beside the island, which then shows", (room.Circles.RightExtra, room.BesideShowing), (0.0, true));
        room.SetBeside(null);
        room.Settle();
        Check("claude pill: and comes out again", room.Circles.RightExtra > 100, true);
        var circles = new IslandSurface();
        circles.Apply(new SurfaceState { State = IslandState.Idle, Look = IslandLook.Pill, Right = new Drawn() });
        circles.Settle();
        double first = Metrics.WindowWidth / 2 + circles.BodyWidth / 2 + Metrics.DetachedGap, middle = Metrics.PillTop + Metrics.DetachedSize / 2;
        Check("claude pill: it is clicked along its whole length, and not past it",
            (circles.Circles.Hit(new Point(first + 150, middle))?.Id, circles.Circles.Hit(new Point(first + 190, middle))?.Id), ("drawn", (string?)null));
        Check("brightness pop-up: the small window at the bottom middle, not a big one or a side one",
            (ShourZnotch.Features.Computer.FlyoutHider.IsFlyout(854, 971, 212, 61, 0, 1920, 1080, 1),
             ShourZnotch.Features.Computer.FlyoutHider.IsFlyout(400, 200, 1100, 600, 0, 1920, 1080, 1),
             ShourZnotch.Features.Computer.FlyoutHider.IsFlyout(1524, 846, 396, 110, 0, 1920, 1080, 1)), (true, false, false));
        LevelBelowTests();
        NewToolTests();

        // the card's Copy goes into the clipboard history too, as the file
        var picture = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[4], 4);
        var copied = ClipboardReader.Read(ScreenshotFeature.CopyData(@"C:\Samples\Shot.png", picture, new byte[4]), DateTime.Now);
        Check("join: a copied screenshot is kept in the clipboard history", (copied?.Kind, copied?.Files.FirstOrDefault()),
            ((ClipKind?)ClipKind.Files, @"C:\Samples\Shot.png"));
    }

    /// Whenever ShourZnotch takes a volume key from Windows, its own capsule must have room, or nothing is shown at all.
    static void RoomForCapsuleTests()
    {
        var broad = new Broad();
        var wide = new IslandAlert { Key = "wide" };
        var card = new IslandAlert { Key = "card", Shape = AlertShape.Expanded, Size = new Size(371, 136) };
        var shot = new IslandAlert { Key = "shot", Shape = AlertShape.Expanded, Size = new Size(340, 84), KeepCircles = true };
        var without = new List<string>();
        foreach (var expanded in new[] { card, shot })
        foreach (var look in new[] { IslandLook.Pill, IslandLook.Notch })
            foreach (var state in Enum.GetValues<IslandState>().Where(TakesKey))
            {
                var surface = new IslandSurface();
                // a circle is offered in every state: the surface itself decides where one stands
                surface.Apply(new SurfaceState
                {
                    State = state, Look = look, Attached = broad, Right = new Act("side", 1),
                    Alert = state == IslandState.AlertWide ? wide : state == IslandState.AlertExpanded ? expanded : null,
                });
                surface.SetBeside(new SideNote("x", Level: 1));
                surface.Settle();
                var capsule = surface.Children.OfType<SideCapsule>().Single();
                double stretched = Canvas.GetLeft(capsule) + capsule.Width * 1.10;
                if (!surface.BesideShowing || stretched > Metrics.WindowWidth) without.Add($"{look} {state}");
            }
        Check("join: every state that takes a volume key has room for the capsule", string.Join(", ", without), "");
    }

    static void NewToolTests()
    {
        var folder = Path.Combine(Path.GetTempPath(), "shourznotch-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var got = new List<ShourZnotch.Features.Screenshots.Shot>();
        using (var watcher = new ShourZnotch.Features.Screenshots.ScreenshotWatcher(folder, s => { lock (got) got.Add(s); }, _ => { }, exports: true))
        {
            File.WriteAllText(Path.Combine(folder, "notes.txt"), "not an export");
            File.WriteAllText(Path.Combine(folder, "Sheet 01.pdf"), "%PDF-1.4 sample");
            for (int i = 0; i < 40 && got.Count == 0; i++) Thread.Sleep(100);
            Thread.Sleep(400);
        }
        Check("export: a new PDF is announced once, a text file never",
            (got.Count, got.FirstOrDefault()?.Title, Path.GetFileName(got.FirstOrDefault()?.Path)), (1, "Export ready", "Sheet 01.pdf"));
        Directory.Delete(folder, true);
    }

    static void LevelBelowTests()
    {
        var surface = new IslandSurface();
        var island = new IslandController(surface, new ActivityManager(Dispatcher.CurrentDispatcher), new SettingsStore(Path.GetTempPath(), inMemory: true), Dispatcher.CurrentDispatcher);
        SideNote? below = null;
        island.Below = note => below = note;
        island.ShowBeside(new SideNote("x", Level: 0.4));
        Check("level: goes to the bar above the taskbar, not beside the island", (below?.Level, surface.BesideShowing), ((double?)0.4, false));
        island.ShowBeside(new SideNote("x", "USB drive"));
        Check("level: a name still stands beside the island", surface.BesideShowing, true);
        island.ShowBeside(new SideNote("x", Level: 0.6));
        Check("level: and a volume change leaves the name there", (below?.Level, surface.BesideShowing), ((double?)0.6, true));
        var bar = new LevelBar();
        bar.Show(new SideNote("\uE995", Level: 0.2), snap: true);
        bar.Show(new SideNote("\uE995", Level: 0.8), snap: false);
        bar.Step(0.016);
        double first = bar.At;
        for (int i = 0; i < 60; i++) bar.Step(0.016);
        Check("level: the blocks glide to the new level and settle", (first > 0.2 && first < 0.8, bar.At), (true, 0.8));
        if (Environment.GetEnvironmentVariable("SHOURZNOTCH_BAR") is { Length: > 0 } picture)
        {
            bar.Show(new SideNote("\uE995", Level: 0.78), snap: true);
            bar.Measure(new Size(LevelBar.Wide, LevelBar.High));
            bar.Arrange(new Rect(0, 0, LevelBar.Wide, LevelBar.High));
            var shot = new RenderTargetBitmap((int)LevelBar.Wide * 3, (int)LevelBar.High * 3, 288, 288, PixelFormats.Pbgra32);
            shot.Render(bar);
            using var file = File.Create(picture);
            new PngBitmapEncoder { Frames = { BitmapFrame.Create(shot) } }.Save(file);
        }
    }

    sealed class Drawn : LiveActivity
    {
        public Drawn() : base("drawn", "Drawn out", 40) => IsActive = true;
        public override double CircleWidth => 180;
        public override FrameworkElement CreateView(ViewSlot slot) => new System.Windows.Controls.Border();
    }

    static void CheerTests()
    {
        Check("headphones: known by name, speakers are not",
            (ShourZnotch.Features.Audio.VolumeFeature.IsHeadphones("Headphones (WH-1000XM5)"), ShourZnotch.Features.Audio.VolumeFeature.IsHeadphones("Galaxy Buds 2"),
             ShourZnotch.Features.Audio.VolumeFeature.IsHeadphones("Speakers (Realtek(R) Audio)")), (true, true, false));

        var surface = new IslandSurface();
        surface.Apply(new SurfaceState { State = IslandState.Idle, Look = IslandLook.Pill });
        surface.Settle();
        int before = surface.Children.Count;
        surface.Apply(new SurfaceState
        {
            State = IslandState.AlertExpanded, Look = IslandLook.Pill,
            Alert = new IslandAlert { Key = "done", Shape = AlertShape.Expanded, Size = new Size(371, 136), Celebrate = true },
        });
        int thrown = surface.Children.Count - before;
        for (int i = 0; i < 12; i++) { FrameClock.Advance(1.0 / 60); surface.Step(1.0 / 60); }
        if (Environment.GetEnvironmentVariable("SHOURZNOTCH_GLASS") is { Length: > 0 } folder)
        {
            surface.Measure(new Size(surface.Width, surface.Height));
            surface.Arrange(new Rect(0, 0, surface.Width, surface.Height));
            surface.UpdateLayout();
            var shot = new RenderTargetBitmap((int)surface.Width * 2, 560, 192, 192, PixelFormats.Pbgra32);
            shot.Render(surface);
            using var file = File.Create(Path.Combine(folder, "cheer.png"));
            new PngBitmapEncoder { Frames = { BitmapFrame.Create(shot) } }.Save(file);
        }
        for (int i = 0; i < 90; i++) FrameClock.Advance(1.0 / 60);
        Check("celebrate: the dots are thrown and then cleared away", (thrown, surface.Children.Count - before), (Burst.Pieces, 0));
    }

    static void GlassTests()
    {
        var surface = new IslandSurface();
        var state = new SurfaceState { State = IslandState.Compact, Look = IslandLook.Pill, Attached = new SampleMusic(), Right = new Act("side", 1) };
        surface.Apply(state);
        surface.Settle();
        // the colour the pill is filled with, seen through a pixel well inside it
        byte Alpha()
        {
            surface.Measure(new Size(surface.Width, surface.Height));
            surface.Arrange(new Rect(0, 0, surface.Width, surface.Height));
            surface.UpdateLayout();
            var shot = new RenderTargetBitmap((int)surface.Width, (int)surface.Height, 96, 96, PixelFormats.Pbgra32);
            shot.Render(surface);
            var pixel = new byte[4];
            shot.CopyPixels(new Int32Rect((int)(surface.Width / 2), (int)(surface.BodyBounds.Top + surface.BodyHeight / 2), 1, 1), pixel, 4, 0);
            if (Environment.GetEnvironmentVariable("SHOURZNOTCH_GLASS") is { Length: > 0 } folder)
            {
                var view = new DrawingVisual();
                using (var dc = view.RenderOpen())
                {
                    var all = new Rect(0, 0, surface.Width, 240);
                    dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0x8F, 0xC3, 0xD0), Color.FromRgb(0x3E, 0x7A, 0x34), 90), null, all);
                    
                    dc.DrawImage(shot, new Rect(0, 0, surface.Width, surface.Height));
                }
                var picture = new RenderTargetBitmap((int)surface.Width * 2, 480, 192, 192, PixelFormats.Pbgra32);
                picture.Render(view);
                var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(picture) } };
                using var file = File.Create(Path.Combine(folder, (surface.Glass ? "glass" : "black") + (surface.State == IslandState.Compact ? ".png" : "-open.png")));
                png.Save(file);
            }
            return pixel[3];
        }
        byte black = Alpha();
        surface.Glass = true; surface.Settle();
        byte glass = Alpha();
        surface.Apply(new SurfaceState { State = IslandState.Expanded, Look = IslandLook.Pill, Attached = new SampleMusic(), Right = new Act("side", 1) });
        surface.Settle();
        Alpha();
        surface.Apply(state); surface.Settle();
        surface.Glass = false; surface.Settle();
        Check("glass: the pill lets what is behind show, and black comes back", (black, glass < 190, glass > 100, Alpha()), ((byte)255, true, true, (byte)255));
    }

    static void VolumeOverCardTests()
    {
        var manager = new ActivityManager(Dispatcher.CurrentDispatcher);
        var surface = new IslandSurface();
        var island = new IslandController(surface, manager, new SettingsStore(Path.GetTempPath(), inMemory: true), Dispatcher.CurrentDispatcher);
        var lead = new Act("lead", 80); var song = new Act("song", 60);
        manager.Register(lead); manager.Register(song);
        lead.On(true); song.On(true);
        island.Update();
        surface.Settle();

        manager.Post(new ScreenshotFeature().GetDemoScenes().First().Alert!);
        surface.Settle();
        Check("join: the screenshot card takes volume keys", (island.State, TakesKey(island.State)), (IslandState.AlertExpanded, true));
        Check("join: the small circles stay beside the screenshot card", surface.Circles.HasRight, true);

        island.ShowBeside(new SideNote("x", Level: 0.5, Push: 1));
        var capsule = surface.Children.OfType<SideCapsule>().Single();
        var shape = (ScaleTransform)capsule.RenderTransform;
        var pushed = Watched(surface.Step, () => shape.ScaleX);
        Check("join: beside the card the capsule shows, stretches and settles",
            (surface.BesideShowing, pushed.High > 1.05, pushed.Ended, shape.ScaleX), (true, true, true, 1.0));
        Check("join: and clear of the card", Canvas.GetLeft(capsule) >= surface.BodyBounds.Right + 7.9, true);

        // a press on a blank part of the card: it lights, and as an alert it does not dip
        surface.Press(new Point(Metrics.WindowWidth / 2 + 60, surface.BodyBounds.Top + 6));
        var lit = surface.Light.Visibility;
        var pressed = Watched(surface.Step, () => Swelled(surface));
        Check("join: a press on the card lights it without a dip",
            (lit, Math.Round(pressed.Low, 9), surface.Light.Visibility), (Visibility.Visible, 1.0, Visibility.Collapsed));

        manager.DismissCurrent(false);
        surface.Settle();
        Check("join: the capsule stays when the card goes", (island.State, surface.Circles.HasRight, surface.BesideShowing),
            (IslandState.Compact, true, true));
        island.ShowBeside(null);
        lead.On(false); song.On(false);
        manager.Unregister(lead); manager.Unregister(song);
    }

    static void SearchBoxTests()
    {
        var page = new ClipboardPage(new ClipHistory(), _ => { });
        page.Measure(new Size(528, 200));
        page.Arrange(new Rect(0, 0, 528, 200));
        page.UpdateLayout();
        var box = Logical<TextBox>(page).Single();
        var frame = (FrameworkElement)((FrameworkElement)box.Parent).Parent;      // the rounded field around it
        var area = frame.TransformToAncestor(page).TransformBounds(new Rect(frame.RenderSize));
        bool InBox(double x)
        {
            for (var d = VisualTreeHelper.HitTest(page, new Point(x, area.Top + area.Height / 2))?.VisualHit; d != null; d = VisualTreeHelper.GetParent(d))
                if (d == box) return true;
            return false;
        }
        // only a click that lands in the box itself asks for the keyboard
        Check("join: the whole search field, ends and all, is the box",
            (area.Width > 200, InBox(area.Left + 3), InBox(area.Left + area.Width / 2), InBox(area.Right - 3)), (true, true, true, true));
    }
}
