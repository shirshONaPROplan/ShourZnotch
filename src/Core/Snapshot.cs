using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Path = System.IO.Path;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace ShourZnotch.Core;

/// --snapshot: renders every DemoScene (and its morphs) to PNG files without any window.
static class Snapshot
{
    const int Scale = 2;
    static readonly double[] Steps = { 0, 0.25, 0.5, 0.75, 1 };

    public static int Run(string directory, string? only, string look)
    {
        Directory.CreateDirectory(directory);
        var looks = look switch
        {
            "pill" => new[] { IslandLook.Pill },
            "notch" => new[] { IslandLook.Notch },
            _ => new[] { IslandLook.Pill, IslandLook.Notch },
        };

        int errors = 0;
        foreach (var (source, get) in DemoScenes.Sources())
        {
            var names = new List<string>();
            if (!Log.Try($"demo scenes of {source}", () => names = get().Select(s => s.Name).ToList())) { errors++; continue; }
            foreach (var name in names)
            {
                if (only != null && !name.StartsWith(only, StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var l in looks)
                {
                    DemoScene Fresh() => get().First(s => s.Name == name);
                    var file = $"{name}-{l.ToString().ToLowerInvariant()}";
                    if (!Log.Try($"snapshot {file}", () => Still(Fresh(), l, Path.Combine(directory, file + ".png")))) errors++;
                    if (!Log.Try($"morph {file}", () =>
                    {
                        var scene = Fresh();
                        if (scene.MorphFrom is not { } from) return;
                        Morph(Fresh(), l, from, scene.State, directory, file + "-morph");
                        Morph(Fresh(), l, scene.State, from, directory, file + "-back");
                    })) errors++;
                }
            }
        }
        return errors + Log.Failures > 0 ? 1 : 0;
    }

    sealed class Stage
    {
        public readonly IslandSurface Surface = new();
        readonly Grid _root = new() { Width = Metrics.WindowWidth, Height = Metrics.WindowHeight };

        public Stage(DemoScene scene)
        {
            var light = new LinearGradientBrush(Color.FromRgb(0xF4, 0xF7, 0xFF), Color.FromRgb(0x3D, 0x7B, 0xF0), new Point(0, 0), new Point(1, 1));
            _root.Children.Add(new Rectangle { Width = Metrics.WindowWidth / 2, HorizontalAlignment = HorizontalAlignment.Left, Fill = light });
            _root.Children.Add(new Rectangle { Width = Metrics.WindowWidth / 2, HorizontalAlignment = HorizontalAlignment.Right, Fill = Theme.Freeze(Color.FromRgb(0x2B, 0x2B, 0x2E)) });
            _root.Children.Add(Surface);
            _root.Measure(new Size(Metrics.WindowWidth, Metrics.WindowHeight));
            _root.Arrange(new Rect(0, 0, Metrics.WindowWidth, Metrics.WindowHeight));
            DemoScenes.Prepare(Surface, scene);
        }

        public RenderTargetBitmap Render()
        {
            _root.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)Metrics.WindowWidth * Scale, (int)Metrics.WindowHeight * Scale, 96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
            bitmap.Render(_root);
            bitmap.Freeze();
            return bitmap;
        }

        public void Layout() => _root.UpdateLayout();
    }

    static void Still(DemoScene scene, IslandLook look, string path)
    {
        var stage = new Stage(scene);
        stage.Surface.Apply(DemoScenes.StateFor(scene, look, scene.State));
        stage.Layout();
        stage.Surface.Settle();
        Save(stage.Render(), path);
    }

    static void Morph(DemoScene scene, IslandLook look, IslandState from, IslandState to, string directory, string name)
    {
        var stage = new Stage(scene);
        var surface = stage.Surface;
        surface.Apply(DemoScenes.StateFor(scene, look, from));
        stage.Layout();
        surface.Settle();
        stage.Layout();

        double w0 = surface.BodyWidth, h0 = surface.BodyHeight;
        surface.Apply(DemoScenes.StateFor(scene, look, to));
        double w1 = surface.TargetWidth, h1 = surface.TargetHeight;
        bool byWidth = Math.Abs(w1 - w0) > 0.5;

        // the crop is centred, so the outer circle needs its room on both sides
        double circles = scene.Outer != null ? 4 * (Metrics.DetachedGap + Metrics.DetachedSize)
            : scene.Right != null || scene.Left != null ? 2 * (Metrics.DetachedGap + Metrics.DetachedSize) : 0;
        double width = Math.Max(w0, w1) + circles + 60;
        double height = Math.Max(h0, h1) + Metrics.PillTop + 16;
        var crop = new Int32Rect(
            (int)((Metrics.WindowWidth - Math.Min(width, Metrics.WindowWidth)) / 2) * Scale, 0,
            (int)Math.Min(width, Metrics.WindowWidth) * Scale, (int)Math.Min(height, Metrics.WindowHeight) * Scale);

        var frames = new List<BitmapSource>();
        foreach (var step in Steps)
        {
            if (step >= 1) surface.Settle();
            else if (step == 0) surface.Step(0);
            else
                for (int i = 0; i < 3000; i++)
                {
                    double now = byWidth ? (surface.BodyWidth - w0) / (w1 - w0) : Math.Abs(h1 - h0) < 0.5 ? i / 100.0 : (surface.BodyHeight - h0) / (h1 - h0);
                    if (now >= step) break;
                    surface.Step(0.001);
                    if (i % 16 == 0) stage.Layout();
                }
            var frame = stage.Render();
            Save(frame, Path.Combine(directory, $"{name}-{(int)(step * 100):000}.png"));
            frames.Add(new CroppedBitmap(frame, crop));
        }
        Save(Stack(frames), Path.Combine(directory, $"{name}-strip.png"));
    }

    static BitmapSource Stack(List<BitmapSource> frames)
    {
        const int gap = 6;
        int w = frames[0].PixelWidth, h = frames[0].PixelHeight;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Theme.Freeze(Colors.Red), null, new Rect(0, 0, w, (h + gap) * frames.Count - gap));
            for (int i = 0; i < frames.Count; i++) dc.DrawImage(frames[i], new Rect(0, i * (h + gap), w, h));
        }
        var bitmap = new RenderTargetBitmap(w, (h + gap) * frames.Count - gap, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return bitmap;
    }

    static void Save(BitmapSource bitmap, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
