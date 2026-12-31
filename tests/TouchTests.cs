using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace ShourZnotch.Core;

/// Small touches: the deeper press, the light under the pointer, the capsule that stretches when pushed,
/// and no memory clean-up while somebody is typing.
static partial class LogicMain
{
    static double Swelled(IslandSurface surface) => surface.BodyBounds.Width / surface.BodyWidth;

    /// Steps until nothing moves. Returns the lowest and highest of what was read on the way, and whether it ended.
    static (double Low, double High, bool Ended) Watched(Func<double, bool> step, Func<double> read)
    {
        double low = read(), high = low;
        for (int i = 0; i < 600; i++)
        {
            bool more = step(1.0 / 60);
            low = Math.Min(low, read()); high = Math.Max(high, read());
            if (!more) return (low, high, true);
        }
        return (low, high, false);
    }

    static partial void TouchTests()
    {
        var store = new SettingsStore(System.IO.Path.GetTempPath(), inMemory: true);
        var manager = new ActivityManager(Dispatcher.CurrentDispatcher);
        var surface = new IslandSurface();
        var island = new IslandController(surface, manager, store, Dispatcher.CurrentDispatcher);
        var lead = new Act("lead", 80); var song = new Act("song", 60);
        manager.Register(lead); manager.Register(song);
        island.Update();
        surface.Settle();
        var middle = new Point(Metrics.WindowWidth / 2 + 20, surface.BodyBounds.Top + 10);
        var light = surface.Light;

        // press and hold
        island.SetPressed(true); surface.Press(middle);
        var held = Watched(surface.Step, () => Swelled(surface));
        Check("press: settles", held.Ended, true);
        Check("press: held at 0.96", Math.Round(Swelled(surface), 4), 0.96);
        Check("press: and goes little past it", held.Low > 0.95, true);
        island.SetPressed(false);
        var back = Watched(surface.Step, () => Swelled(surface));
        Check("press: back to exactly its size", (back.Ended, Math.Round(Swelled(surface), 9)), (true, 1.0));

        // a click shorter than a frame
        island.SetPressed(true); surface.Press(middle); island.SetPressed(false);
        var quick = Watched(surface.Step, () => Swelled(surface));
        Check("click: still dips visibly", quick.Low < 0.98, true);
        Check("click: and returns to exactly 1", (quick.Ended, Math.Round(Swelled(surface), 9)), (true, 1.0));
        for (int i = 0; i < 20; i++) surface.Press(middle);
        Check("click: many at once do not pile up", Watched(surface.Step, () => Swelled(surface)).Low > 0.965, true);

        // the light
        surface.Press(middle);
        var at = new Point(20, middle.Y - surface.BodyBounds.Top);
        Check("light: starts under the pointer", (Math.Round(light.At.X), Math.Round(light.At.Y)), (Math.Round(at.X), Math.Round(at.Y)));
        Check("light: at full strength, small", (light.Visibility, light.Opacity, light.Radius < 20), (Visibility.Visible, PressLight.Strongest, true));
        Check("light: takes no clicks", light.IsHitTestVisible, false);
        surface.Step(0.2);
        Check("light: spreading and fading", light.Radius > 60 && light.Opacity > 0.05 && light.Opacity < 0.15, true);
        surface.Step(0.2);
        Check("light: past the body before it is out", light.Radius > surface.BodyWidth, true);
        surface.Press(new Point(Metrics.WindowWidth / 2 - 30, middle.Y));
        Check("light: a new press starts it again", (light.Opacity, Math.Round(light.At.X) < 0, light.Radius < 20), (PressLight.Strongest, true, true));
        var lit = Watched(surface.Step, () => light.Opacity);
        Check("light: ends unseen", (lit.Ended, light.Opacity, light.Visibility), (true, 0.0, Visibility.Collapsed));
        Check("light: settled means settled", surface.Step(1.0 / 60), false);

        // and it is really drawn: on the body, and nowhere outside it
        surface.Settle();
        System.Windows.Media.Imaging.RenderTargetBitmap Drawn()
        {
            surface.Measure(new Size(Metrics.WindowWidth, Metrics.WindowHeight));
            surface.Arrange(new Rect(0, 0, Metrics.WindowWidth, Metrics.WindowHeight));
            surface.UpdateLayout();
            var picture = new System.Windows.Media.Imaging.RenderTargetBitmap(
                (int)Metrics.WindowWidth, (int)Metrics.WindowHeight, 96, 96, PixelFormats.Pbgra32);
            picture.Render(surface);
            return picture;
        }
        (int Red, int Alpha) Pixel(System.Windows.Media.Imaging.BitmapSource picture, double x, double y)
        {
            var dot = new byte[4];
            picture.CopyPixels(new Int32Rect((int)x, (int)y, 1, 1), dot, 4, 0);
            return (dot[2], dot[3]);
        }
        var spot = new Point(Metrics.WindowWidth / 2 + 45, surface.BodyBounds.Top + surface.BodyBounds.Height / 2);
        double under = surface.BodyBounds.Bottom + 8;
        var dark = Drawn();
        surface.Press(spot); surface.Step(0.03);
        var glowing = Drawn();
        Check("light: seen on the body", Pixel(glowing, spot.X, spot.Y).Red - Pixel(dark, spot.X, spot.Y).Red > 25, true);
        Check("light: not outside it", Pixel(glowing, spot.X, under).Alpha, 0);
        surface.Settle();
        Check("light: and nothing left behind", Pixel(Drawn(), spot.X, spot.Y), Pixel(dark, spot.X, spot.Y));

        // the side circle
        lead.On(true); song.On(true);
        surface.Settle();
        var circles = surface.Circles;
        island.SetPressed(true, song);
        var dip = Watched(surface.Step, () => circles.Swell(song));
        Check("circle: held at 0.92", (dip.Ended, Math.Round(circles.Swell(song), 4)), (true, 0.92));
        Check("circle: the body stays its size", Math.Round(Swelled(surface), 9), 1.0);
        island.SetPressed(false);
        Watched(surface.Step, () => circles.Swell(song));
        Check("circle: and lets go", circles.Swell(song), 1.0);
        island.SetPressed(true, song); island.SetPressed(false);
        var tap = Watched(surface.Step, () => circles.Swell(song));
        Check("circle: a quick click dips", tap.Low < 0.97 && circles.Swell(song) == 1.0, true);
        surface.SetCircleHover(song); surface.SetCirclePressed(song); surface.SetCircleHover(song);
        Watched(surface.Step, () => circles.Swell(song));
        Check("circle: hovering does not undo the press", Math.Round(circles.Swell(song), 4), 0.92);
        surface.SetCirclePressed(null);
        Watched(surface.Step, () => circles.Swell(song));
        Check("circle: back to the hover size", Math.Round(circles.Swell(song), 4), 1.08);
        surface.SetCircleHover(null); surface.Settle();

        // reduced motion: nothing moves
        surface.ReducedMotion = true;
        island.SetPressed(true); surface.Press(middle);
        var still = Watched(surface.Step, () => Swelled(surface));
        Check("still: no dip", (Math.Round(still.Low, 9), Math.Round(still.High, 9)), (1.0, 1.0));
        Check("still: no light", (light.Visibility, light.Opacity), (Visibility.Collapsed, 0.0));
        island.SetPressed(false);
        island.SetPressed(true, song);
        var calm = Watched(surface.Step, () => circles.Swell(song));
        Check("still: no circle dip", (calm.Low, calm.High), (1.0, 1.0));
        island.SetPressed(false);
        surface.ReducedMotion = false;
        surface.Press(middle); surface.ReducedMotion = true; surface.Step(1.0 / 60);
        Check("still: switched on mid-glow, the light goes", light.Visibility, Visibility.Collapsed);
        surface.ReducedMotion = false;
        lead.On(false); song.On(false);
        manager.Unregister(lead); manager.Unregister(song);

        StretchTests();

        // memory
        Check("tidy: waits while somebody is typing", ShourZnotchApp.TidyWait(TimeSpan.FromSeconds(4.9)), TimeSpan.FromSeconds(20));
        Check("tidy: goes ahead after 5 s of quiet", ShourZnotchApp.TidyWait(TimeSpan.FromSeconds(5)) == null, true);
    }

    static void StretchTests()
    {
        SideNote Level(int push) => new("", Level: 0.5, Push: push);
        var capsule = new SideCapsule();
        var shape = (ScaleTransform)capsule.RenderTransform;
        double width = capsule.Width;
        // where its two ends are drawn
        double Left() => shape.CenterX * (1 - shape.ScaleX);
        double Right() => shape.CenterX + (width - shape.CenterX) * shape.ScaleX;

        capsule.Show(Level(0), snap: true);
        var none = Watched(capsule.Step, () => shape.ScaleX);
        Check("stretch: no push, no change", (none.Ended, none.Low, none.High, shape.ScaleY), (true, 1.0, 1.0, 1.0));

        capsule.Show(Level(1), snap: true);              // the first push arrives together with the capsule
        double left = 0, right = 0, thin = 1;
        var up = Watched(dt =>
        {
            bool more = capsule.Step(dt);
            left = Math.Max(left, Math.Abs(Left())); right = Math.Max(right, Right() - width); thin = Math.Min(thin, shape.ScaleY);
            return more;
        }, () => shape.ScaleX);
        Check("stretch: up, wider", up.High > 1.06 && up.High <= 1.10, true);
        Check("stretch: and a little lower", thin < 0.975 && thin >= 0.95, true);
        Check("stretch: up reaches out to the right, the left end stays", right > 5 && left < 0.5, true);
        Check("stretch: settles to its own shape", (up.Ended, shape.ScaleX, shape.ScaleY), (true, 1.0, 1.0));
        Check("stretch: the width never changes", capsule.Width, width);

        capsule.Show(Level(-1), snap: false);
        capsule.Step(0.08);
        Check("stretch: down reaches out to the left, the right end stays",
            (Left() < -5, Math.Round(Right(), 6)), (true, width));
        Watched(capsule.Step, () => shape.ScaleX);

        double most = 1, least = 1;
        for (int i = 0; i < 60; i++)                     // a key held down repeats about 30 times a second
        {
            capsule.Show(Level(1), snap: false);
            for (int f = 0; f < 4; f++)
            {
                capsule.Step(1.0 / 120);
                most = Math.Max(most, shape.ScaleX); least = Math.Min(least, shape.ScaleY);
            }
        }
        Check("stretch: repeats do not add up", most <= 1.10 + 1e-9 && least >= 0.95 - 1e-9, true);
        Check("stretch: and it lets go after them", (Watched(capsule.Step, () => shape.ScaleX).Ended, shape.ScaleX), (true, 1.0));

        // turned round while stretched: no end jumps
        capsule.Show(Level(1), snap: false); capsule.Step(0.08);
        double wasLeft = Left(), wasRight = Right(), jump = 0;
        capsule.Show(Level(-1), snap: false);
        for (int i = 0; i < 120; i++)
        {
            jump = Math.Max(jump, Math.Max(Math.Abs(Left() - wasLeft), Math.Abs(Right() - wasRight)));
            wasLeft = Left(); wasRight = Right();
            capsule.Step(1.0 / 240);
        }
        // it moves fast, under 2 px in each 240th of a second; changing the held end while stretched would jump 7
        Check("stretch: turning round moves smoothly", jump < 2.5, true);
        Watched(capsule.Step, () => shape.ScaleX);

        capsule.Show(Level(1), snap: false, still: true);
        var calm = Watched(capsule.Step, () => shape.ScaleX);
        Check("stretch: none with reduced motion", (calm.Low, calm.High, shape.ScaleY), (1.0, 1.0, 1.0));
        capsule.Show(Level(1), snap: false); capsule.Step(0.08);
        capsule.Show(Level(1), snap: true, still: true);
        Check("stretch: switched on mid-stretch, it goes straight back", (shape.ScaleX, shape.ScaleY), (1.0, 1.0));
    }
}
