using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ShourZnotch.Features.Tools;

namespace ShourZnotch.Core;

/// The six from the animation reels: hold to clear, the gliding tab highlight, buttons that dip,
/// the tick that draws itself, easier signs and the quicker opening.
static partial class LogicMain
{
    static void Frames(double seconds)
    {
        for (double t = 0; t < seconds - 1e-9; t += 1.0 / 60) FrameClock.Advance(1.0 / 60);
    }

    static IEnumerable<T> Under<T>(object root)
    {
        if (root is T hit) yield return hit;
        if (root is DependencyObject d)
            foreach (var child in LogicalTreeHelper.GetChildren(d))
                foreach (var deeper in Under<T>(child)) yield return deeper;
    }

    static void SixTests()
    {
        // hold to clear
        foreach (bool still in new[] { false, true })
        {
            FrameClock.Reduced = still;
            int cleared = 0;
            var chip = new HoldChip("Hold to clear", () => cleared++);
            chip.Press(); Frames(0.4); chip.LetGo(); Frames(1);
            Check($"hold: let go early, nothing happens (still {still})", (cleared, chip.Progress), (0, 0.0));
            chip.Press(); Frames(0.7);
            Check($"hold: not before its time (still {still})", cleared, 0);
            Frames(1.5);
            Check($"hold: once, however long it is held (still {still})", (cleared, chip.Progress), (1, 0.0));
            chip.Press(); chip.LetGo(); Frames(1);
            Check($"hold: a click alone does nothing (still {still})", cleared, 1);
        }
        FrameClock.Reduced = false;

        // pressing again while the fill is still draining starts over
        int wiped = 0;
        var again = new HoldChip("Hold to clear", () => wiped++);
        again.Press(); Frames(0.7); again.LetGo(); Frames(0.05);
        again.Press(); Frames(0.7);
        Check("hold: a second press does not carry on from the first", wiped, 0);
        again.LetGo();
        for (int i = 0; i < 40; i++) { again.Press(); Frames(0.2); again.LetGo(); Frames(1.0 / 60); }
        Check("hold: short presses never add up", wiped, 0);
        Frames(1);

        // the button on the clipboard page is that chip, driven by the mouse
        var history = new ClipHistory();
        history.Add(new ClipEntry { Kind = ClipKind.Text, Text = "one", Copied = DateTime.Now });
        var clear = Under<Button>(new ClipboardPage(history, _ => { })).First(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Hold to clear");
        void Mouse_(RoutedEvent what) => clear.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = what });
        clear.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Mouse_(UIElement.PreviewMouseLeftButtonDownEvent); Frames(0.4); Mouse_(UIElement.PreviewMouseLeftButtonUpEvent); Frames(1);
        Check("clear: a click or a short hold keeps the history", history.Entries.Count, 1);
        Mouse_(UIElement.PreviewMouseLeftButtonDownEvent); Frames(1); Mouse_(UIElement.PreviewMouseLeftButtonUpEvent);
        Check("clear: a full hold empties it", history.Entries.Count, 0);

        // buttons dip, and keep their full size for the pointer
        var button = Theme.IconButton("\uE718", 14, 32, "test", () => { });
        var host = new Canvas { Children = { button } };
        host.Measure(new Size(100, 100)); host.Arrange(new Rect(0, 0, 100, 100));
        void Send(RoutedEvent what) => button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = what });
        var face = (FrameworkElement)button.Template.FindName("bg", button);
        Send(UIElement.PreviewMouseLeftButtonDownEvent); Frames(1);
        Check("dip: the face shrinks", Math.Round(((ScaleTransform)face.RenderTransform).ScaleX, 2), Math.Round(Dip.Scale(32), 2));
        // nothing is on screen here, so ask the geometry: the outermost point of the button still hits something
        Check("dip: the edge still takes the press", VisualTreeHelper.HitTest(button, new Point(0.5, 16)) != null, true);
        Send(UIElement.PreviewMouseLeftButtonUpEvent); Frames(1);
        Check("dip: and comes back", ((ScaleTransform)face.RenderTransform).ScaleX, 1.0);
        Check("dip: a long row barely moves", Dip.Scale(400) > 0.98, true);

        // the tab highlight
        var surface = new IslandSurface();
        var panel = surface.Panel;
        PanelPage Page(string id) => new() { Id = id, Title = id, Glyph = "\uE718", Order = 0, Create = () => new Grid() };
        var pages = new[] { Page("a"), Page("b"), Page("c") };
        panel.SetPages(pages);
        panel.Show(pages[0], false);
        Check("tabs: the highlight starts on the tab", (panel.Glide.Left, panel.Glide.Width), (2.0, 32.0));
        panel.Show(pages[2], true);
        for (int i = 0; i < 6; i++) panel.Step(1.0 / 60);
        Check("tabs: it stretches on the way, front edge first", panel.Glide.Width > 36, true);
        for (int i = 0; i < 120; i++) panel.Step(1.0 / 60);
        Check("tabs: and ends on the chosen one", (panel.Glide.Left, panel.Glide.Width), (74.0, 32.0));

        // the tick
        var capsule = new SideCapsule();
        capsule.Show(new SideNote(TickArt.Glyph, "Safe to unplug"), true);
        Check("tick: draws on a capsule that is only now appearing", capsule.Drawn, 0.0);
        for (int i = 0; i < 60; i++) capsule.Step(1.0 / 60);
        Check("tick: and finishes", capsule.Drawn, 1.0);
        capsule.Show(new SideNote(TickArt.Glyph, "Safe to unplug"), true, still: true);
        Check("tick: already drawn with Reduce motion", capsule.Drawn, 1.0);

        // a mark that nobody can see yet waits to draw itself
        var hidden = new IslandSurface();
        var ready = new Dictionary<string, IslandMark> { ["ready"] = new IslandMark(TickArt.Glyph, Colors.Green) };
        SurfaceState In(IslandState state) => new() { State = state, Look = IslandLook.Pill };
        hidden.Apply(In(IslandState.Line)); hidden.Settle();
        hidden.SetMarks(ready); hidden.Settle();
        Check("tick: not drawn while the island is only a line", hidden.TickDrawn("ready"), 0.0);
        hidden.Apply(In(IslandState.Idle)); hidden.Settle();
        Check("tick: draws once it shows", hidden.TickDrawn("ready"), 1.0);

        // the signs by the time
        var manager = new ActivityManager(Dispatcher.CurrentDispatcher);
        var island = new IslandSurface();
        var controller = new IslandController(island, manager, new SettingsStore(Path.GetTempPath(), inMemory: true), Dispatcher.CurrentDispatcher);
        controller.Update(); island.Settle();
        string hit = "";
        controller.SetMark("first", new IslandMark("\uE8D7", Colors.Blue, () => hit = "first", 0));
        island.Settle();
        double cx = Metrics.WindowWidth / 2, y = island.BodyBounds.Top + island.BodyBounds.Height / 2;
        string At(double x) { hit = "-"; island.MarkAt(new Point(cx + x, y))?.Invoke(); return hit; }
        Check("signs: a lone one reaches towards the end of the pill", (At(-57), At(-34), At(-22)), ("first", "first", "first"));
        Check("signs: not over the clock", At(-18), "-");
        controller.SetMark("second", new IslandMark("\uE88E", Colors.White, () => hit = "second", 9));
        island.Settle();
        Check("signs: of two, the nearest", (At(-39), At(-45)), ("first", "second"));
        controller.SetMark("second", new IslandMark("\uE945", Colors.Green, null, 9));
        island.Settle();
        Check("signs: one that takes no click keeps its own ground", At(-48), "-");

        // over something busy that does not keep the time, the reach stops with the free middle
        var busy = new Act("busy", 60);
        manager.Register(busy); busy.On(true);
        controller.SetMark("second", new IslandMark("\uE88E", Colors.White, () => hit = "second", 9));
        controller.Update(); island.Settle();
        y = island.BodyBounds.Top + island.BodyBounds.Height / 2;
        Check("signs: the outer one stops at the edge of the middle", (At(-68), At(-58), island.BodyWidth > 140), ("-", "second", true));

        // beside the time of a song the reach is the other way round
        busy.On(false);
        var song = new Act("song", 60) { Keeps = true };
        manager.Register(song); song.On(true);
        controller.SetMark("second", null);
        controller.Update(); island.Settle();
        y = island.BodyBounds.Top + island.BodyBounds.Height / 2;
        Check("signs: beside the time they reach away from it", (At(-7), At(-42), At(-45)), ("first", "first", "-"));

        // the quicker opening
        Check("open: quick unless told otherwise", (Springs.Open, new GeneralSettings().OpenFaster), (Springs.Quick, true));
        Check("open: quicker than before", Springs.Quick.Response < Springs.Relaxed.Response, true);
    }
}
