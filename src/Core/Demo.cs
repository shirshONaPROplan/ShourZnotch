using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace ShourZnotch.Core;

/// Turns a DemoScene into what the surface understands, and lists every source of scenes.
static class DemoScenes
{
    /// Each source builds brand new views every time it is called (a shared element can have only one parent).
    public static List<(string Name, Func<IEnumerable<DemoScene>> Get)> Sources()
    {
        var list = new List<(string, Func<IEnumerable<DemoScene>>)> { ("core", CoreScenes.Get) };
        foreach (var type in FeatureRegistry.FeatureTypes())
            list.Add((type.Name, () => ((IslandFeature)Activator.CreateInstance(type)!).GetDemoScenes()));
        return list;
    }

    public static SurfaceState StateFor(DemoScene scene, IslandLook look, IslandState state) => new()
    {
        State = state,
        Look = look,
        Attached = scene.Attached,
        Right = scene.Right,
        Left = scene.Left,
        Outer = scene.Outer,
        Alert = scene.Alert,
        Page = scene.Page,
        LineColour = scene.Attached is { } a ? Color.FromArgb(0xB3, a.Tint.R, a.Tint.G, a.Tint.B) : null,
    };

    /// A few extra tabs so that a single demo page does not sit alone in the header.
    public static IReadOnlyList<PanelPage> PagesFor(PanelPage page)
    {
        PanelPage Other(string id, string title, string glyph, int order) => new()
        {
            Id = id, Title = title, Glyph = glyph, Order = order, Create = () => new Grid(),
        };
        return new[] { page, Other("demo-b", "Clipboard", "\uE77F", 2), Other("demo-c", "Timers", "\uE916", 3), Other("demo-d", "Notes", "\uE70B", 4) }
            .Where(p => p == page || p.Id != page.Id).ToList();
    }

    public static void Prepare(IslandSurface surface, DemoScene scene)
    {
        if (scene.Page != null)
        {
            surface.SetPages(PagesFor(scene.Page));
        }
        surface.SetIndicators(scene.Indicator is { } c
            ? new Dictionary<string, Color> { ["demo"] = c }
            : new Dictionary<string, Color>());
        surface.SetMarks(scene.Marks ?? new Dictionary<string, IslandMark>());
        surface.SetBeside(scene.Beside);
    }
}

/// --demo: the real window showing every sample scene for 3 seconds, round and round. For judging by eye.
static class DemoRunner
{
    public static DispatcherTimer Start(IslandWindow window, IslandLook look)
    {
        var sources = DemoScenes.Sources();
        var names = new List<(Func<IEnumerable<DemoScene>> Get, string Name)>();
        foreach (var (source, get) in sources)
            Log.Try($"demo scenes {source}", () => { foreach (var s in get()) names.Add((get, s.Name)); });

        // one instance per source and round, so that activities keep their identity while they morph
        var cache = new Dictionary<Func<IEnumerable<DemoScene>>, List<DemoScene>>();
        int at = 0;
        void Next()
        {
            if (names.Count == 0) return;
            var (get, name) = names[at++ % names.Count];
            Log.Try($"demo scene {name}", () =>
            {
                if (!cache.TryGetValue(get, out var scenes)) cache[get] = scenes = get().ToList();
                var scene = scenes.First(s => s.Name == name);
                DemoScenes.Prepare(window.Surface, scene);
                if (scene.MorphFrom is { } from)
                {
                    window.Surface.Apply(DemoScenes.StateFor(scene, look, from));
                    var later = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(1) };
                    later.Tick += (_, _) => { later.Stop(); window.Surface.Apply(DemoScenes.StateFor(scene, look, scene.State)); };
                    later.Start();
                }
                else window.Surface.Apply(DemoScenes.StateFor(scene, look, scene.State));
            });
        }
        var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += (_, _) => Next();
        timer.Start();
        Next();
        return timer;
    }
}

/// Core's own sample content: enough to review the engine before any feature exists.
static class CoreScenes
{
    static DemoScene Combo(string name, params LiveActivity[] ranked)
    {
        var (centre, left, right) = ActivityManager.Arrange(ranked.OrderByDescending(a => a.Priority).ToList());
        return new DemoScene
        {
            Name = name, State = centre != null ? IslandState.Compact : IslandState.Idle,
            Attached = centre, Left = left, Right = right,
        };
    }

    public static IEnumerable<DemoScene> Get()
    {
        yield return new DemoScene { Name = "core-idle", State = IslandState.Idle };
        yield return new DemoScene { Name = "core-idle-clock", State = IslandState.Idle, MorphFrom = IslandState.Line };
        yield return new DemoScene { Name = "core-idle-dots", State = IslandState.Idle, Indicator = Theme.Green };
        yield return new DemoScene { Name = "core-line", State = IslandState.Line, Attached = new SampleMusic(), MorphFrom = IslandState.Idle };
        yield return new DemoScene { Name = "core-music-compact", State = IslandState.Compact, Attached = new SampleMusic(), Indicator = Theme.Green };
        yield return new DemoScene { Name = "core-music-enter", State = IslandState.Compact, Attached = new SampleMusic(), MorphFrom = IslandState.Idle };
        yield return new DemoScene { Name = "core-music-expanded", State = IslandState.Expanded, Attached = new SampleMusic(), MorphFrom = IslandState.Compact };
        yield return new DemoScene { Name = "core-open-with-circles", State = IslandState.Expanded, Attached = new SampleMusic(), Left = new SampleDownloads(), Right = new SampleAgent() };
        yield return new DemoScene { Name = "core-timer-compact", State = IslandState.Compact, Attached = new SampleTimer(false) };
        yield return new DemoScene { Name = "core-timer-expanded", State = IslandState.Expanded, Attached = new SampleTimer(false), MorphFrom = IslandState.Compact };
        yield return new DemoScene { Name = "core-keyline", State = IslandState.Compact, Attached = new SampleTimer(true) };
        yield return new DemoScene { Name = "core-two-activities", State = IslandState.Compact, Attached = new SampleTimer(false), Right = new SampleMusic(), MorphFrom = IslandState.Idle };
        yield return new DemoScene { Name = "core-three-activities", State = IslandState.Compact, Attached = new SampleTimer(false), Right = new SampleMusic(), Left = new SampleAgent() };
        // who sits where (DESIGN 3): music or a timer in the middle, downloads left, Claude right
        yield return Combo("core-circles-idle-downloads", new SampleDownloads());
        yield return Combo("core-circles-music-downloads", new SampleMusic(), new SampleDownloads());
        yield return Combo("core-circles-music-claude", new SampleMusic(), new SampleAgent());
        yield return Combo("core-circles-timer-music", new SampleTimer(false), new SampleMusic());
        yield return Combo("core-circles-music-claude-downloads", new SampleMusic(), new SampleAgent(), new SampleDownloads());
        yield return Combo("core-circles-timer-music-downloads", new SampleTimer(false), new SampleMusic(), new SampleDownloads());
        yield return Combo("core-circles-claude-downloads", new SampleAgent(), new SampleDownloads());
        yield return Combo("core-circles-four", new SampleTimer(false), new SampleMusic(), new SampleAgent(), new SampleDownloads());
        yield return new DemoScene { Name = "core-alert-wide", State = IslandState.AlertWide, Alert = WideAlert(), MorphFrom = IslandState.Idle };
        yield return new DemoScene { Name = "core-alert-expanded", State = IslandState.AlertExpanded, Alert = BigAlert(), MorphFrom = IslandState.Idle };
        yield return new DemoScene { Name = "core-panel", State = IslandState.Panel, Page = SamplePage(), MorphFrom = IslandState.Idle };
    }

    static IslandAlert WideAlert() => new()
    {
        Key = "sample-power",
        Tint = Theme.Green,
        Leading = () => Row(Theme.Icon("\uE945", 16, Theme.Freeze(Theme.Green)), Theme.Text("Charging", 14, FontWeights.SemiBold)),
        Trailing = () => Theme.Number("82%", 14, FontWeights.SemiBold, Theme.Freeze(Theme.Green)),
    };

    static IslandAlert BigAlert() => new()
    {
        Key = "sample-device",
        Shape = AlertShape.Expanded,
        Expanded = () =>
        {
            var root = new DockPanel { Margin = new Thickness(20, 0, 20, 0) };
            var icon = Theme.Icon("\uE7F6", 34);
            icon.Margin = new Thickness(0, 0, 16, 0);
            DockPanel.SetDock(icon, Dock.Left);
            var ring = new Grid { Width = 40, Height = 40, VerticalAlignment = VerticalAlignment.Center };
            ring.Children.Add(Theme.Ring(40, 4, 1, Theme.Fill));
            ring.Children.Add(Theme.Ring(40, 4, 0.76, Theme.Freeze(Theme.Green)));
            var pct = Theme.Number("76", 13, FontWeights.SemiBold);
            pct.HorizontalAlignment = HorizontalAlignment.Center;
            ring.Children.Add(pct);
            DockPanel.SetDock(ring, Dock.Right);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(Theme.Text("Headphones", 16, FontWeights.SemiBold));
            text.Children.Add(Theme.Text("Connected", 14, FontWeights.Normal, Theme.Secondary));
            root.Children.Add(icon.In(0));
            root.Children.Add(ring.In(1));
            root.Children.Add(text.In(0));
            return root;
        },
    };

    static StackPanel Row(FrameworkElement a, FrameworkElement b)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        b.Margin = new Thickness(8, 0, 0, 0);
        p.Children.Add(a); p.Children.Add(b);
        return p;
    }

    static PanelPage SamplePage() => new()
    {
        Id = "demo-a",
        Title = "Sample page",
        Glyph = "\uE721",
        Order = 1,
        Height = 320,
        Create = () =>
        {
            var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Rows = 2, Margin = new Thickness(4, 4, 4, 16) };
            foreach (var (name, value) in new[] { ("Processor", "18%"), ("Graphics", "42%"), ("Memory", "12.4 GB"), ("Network", "3.2 MB/s") })
            {
                var stack = new StackPanel { Margin = new Thickness(16, 14, 16, 14) };
                stack.Children.Add(Theme.Text(name, 11.5, FontWeights.Medium, Theme.Secondary));
                stack.Children.Add(Theme.Number(value, 34, FontWeights.Light));
                grid.Children.Add(new Border { Background = Theme.Fill, CornerRadius = new CornerRadius(18), Margin = new Thickness(4), Child = stack });
            }
            return grid;
        },
    };
}

/// A stand-in for Now Playing using the positions of DESIGN 2.7: two shared elements and a staggered view.
sealed class SampleMusic : LiveActivity
{
    readonly SharedElement[] _shared;

    public override bool ShowsTime => true;

    public SampleMusic() : base("sample-music", "Sample music", 60)
    {
        IsActive = true;
        Tint = Theme.SpotifyGreen;
        _shared = new[]
        {
            new SharedElement
            {
                Key = "art",
                Element = Art(60),
                NaturalSize = new Size(60, 60),
                ClipToRadius = true,
                PoseFor = (state, look, body) => state switch
                {
                    IslandState.Compact when look == IslandLook.Pill => new ElementPose(body.Width - body.Height + 5.5, 5.5, body.Height - 11, body.Height - 11, (body.Height - 11) / 2),
                    IslandState.Compact => new ElementPose(body.Width - body.Height + 2, 5, body.Height - 10, body.Height - 10, 6),
                    IslandState.Expanded => new ElementPose(20, 20, 60, 60, 18),
                    _ => null,
                },
            },
            new SharedElement
            {
                Key = "wave",
                Element = Wave(),
                NaturalSize = new Size(26, 20),
                PoseFor = (state, look, body) => state switch
                {
                    IslandState.Compact => new ElementPose(body.Width - body.Height - 24.5, (body.Height - 17) / 2, 22, 17),
                    IslandState.Expanded => new ElementPose(body.Width - 46, 30, 26, 20),
                    _ => null,
                },
            },
        };
    }

    public override Size ExpandedSize => new(371, 204);
    public override IReadOnlyList<SharedElement> SharedElements => _shared;

    static FrameworkElement Art(double size)
    {
        var canvas = new Canvas { Width = size, Height = size };
        var sky = new LinearGradientBrush(Color.FromRgb(0xFF, 0xB2, 0x3E), Color.FromRgb(0x8E, 0x1B, 0x2F), 55);
        sky.Freeze();
        canvas.Children.Add(new Rectangle { Width = size, Height = size, Fill = sky });
        var sun = new Ellipse { Width = size * 0.45, Height = size * 0.45, Fill = Theme.Freeze(Color.FromRgb(0xFF, 0xE2, 0x9A)) };
        Canvas.SetLeft(sun, size * 0.38); Canvas.SetTop(sun, size * 0.18);
        canvas.Children.Add(sun);
        var hill = new Path { Fill = Theme.Freeze(Color.FromRgb(0x23, 0x0F, 0x1C)), Data = Geometry.Parse(System.FormattableString.Invariant($"M0,{size * 0.72} C{size * 0.3},{size * 0.45} {size * 0.55},{size * 0.95} {size},{size * 0.62} L{size},{size} L0,{size} Z")) };
        canvas.Children.Add(hill);
        return canvas;
    }

    static FrameworkElement Wave()
    {
        var canvas = new Canvas { Width = 26, Height = 20 };
        double width = 26 / 8.2, pitch = width * 1.8, start = (26 - (pitch * 4 + width)) / 2;
        var brush = Theme.Freeze(Theme.SpotifyGreen);
        double[] level = { 0.55, 0.9, 0.7, 1.0, 0.4 };
        for (int i = 0; i < 5; i++)
        {
            var bar = new Rectangle { Width = width, Height = 20 * level[i], RadiusX = width / 2, RadiusY = width / 2, Fill = brush };
            Canvas.SetLeft(bar, start + i * pitch); Canvas.SetTop(bar, 10 - bar.Height / 2);
            canvas.Children.Add(bar);
        }
        return canvas;
    }

    public override FrameworkElement CreateView(ViewSlot slot)
    {
        if (slot == ViewSlot.Minimal)
            return new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Background = new VisualBrush(Art(28)) };
        if (slot != ViewSlot.Expanded) return new Border { Width = 1, Height = 1 };

        var root = new Canvas { Width = 371, Height = 204 };
        void Put(FrameworkElement e, double x, double y, int group)
        {
            Canvas.SetLeft(e, x); Canvas.SetTop(e, y);
            root.Children.Add(e.In(group));
        }

        var title = Theme.Text("Sample Track Title", 16, FontWeights.SemiBold);
        title.Width = 215;
        Put(title, 94, 28, 0);
        var artist = Theme.Text("Sample Artist", 15, FontWeights.Normal, Theme.Secondary);
        artist.Width = 215;
        Put(artist, 94, 50, 0);

        Put(Theme.Number("1:40", 11.5, FontWeights.Medium, Theme.Secondary), 20, 98, 1);
        var total = Theme.Number("3:20", 11.5, FontWeights.Medium, Theme.Secondary);
        total.Width = 40; total.TextAlignment = TextAlignment.Right;
        Put(total, 311, 98, 1);
        var track = new Canvas { Width = 251, Height = 10 };
        var back = new Rectangle { Width = 251, Height = 6, RadiusX = 3, RadiusY = 3, Fill = Theme.Tertiary };
        var fill = new Rectangle { Width = 125, Height = 6, RadiusX = 3, RadiusY = 3, Fill = Theme.Primary };
        var knob = new Ellipse { Width = 10, Height = 10, Fill = Theme.Primary };
        Canvas.SetTop(back, 2); Canvas.SetTop(fill, 2); Canvas.SetLeft(knob, 120);
        track.Children.Add(back); track.Children.Add(fill); track.Children.Add(knob);
        Put(track, 60, 101, 1);

        var shuffle = Theme.IconButton("\uE8B1", 20, 40, "Shuffle", () => { });
        Put(shuffle, 22, 137, 2);
        Put(Glyph("M1.25,0 L1.25,20 M20,1 L6,10 L20,19 Z", "Previous"), 108, 147, 2);
        Put(Glyph("M0,0 L7,0 L7,28 L0,28 Z M13,0 L20,0 L20,28 L13,28 Z", "Pause"), 175.5, 143, 2);
        Put(Glyph("M18.75,0 L18.75,20 M0,1 L14,10 L0,19 Z", "Next"), 243, 147, 2);
        Put(Theme.IconButton("\uE7F5", 20, 40, "Output", () => { }), 309, 137, 2);
        return root;
    }

    static FrameworkElement Glyph(string data, string name)
    {
        var path = new Path
        {
            Data = Geometry.Parse(data), Fill = Theme.Primary, Stroke = Theme.Primary,
            StrokeThickness = 1.5, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
        };
        System.Windows.Automation.AutomationProperties.SetName(path, name);
        return path;
    }
}

sealed class SampleTimer : LiveActivity
{
    readonly bool _keyLine;

    public SampleTimer(bool keyLine) : base("sample-timer", "Sample timer", 80)
    {
        IsActive = true;
        Tint = Theme.Orange;
        _keyLine = keyLine;
    }

    public override bool ShowKeyLine => _keyLine;
    public override Size ExpandedSize => new(371, 120);

    static FrameworkElement Ring(double size)
    {
        var grid = new Grid { Width = size, Height = size };
        grid.Children.Add(Theme.Ring(size, 3, 1, Theme.Fill));
        grid.Children.Add(Theme.Ring(size, 3, 0.68, Theme.Freeze(Theme.Orange)));
        return grid;
    }

    public override FrameworkElement CreateView(ViewSlot slot)
    {
        var orange = Theme.Freeze(Theme.Orange);
        switch (slot)
        {
            case ViewSlot.Leading: return Ring(20);
            case ViewSlot.Minimal: return Ring(24);
            case ViewSlot.Trailing: return Theme.Number("24:31", 14, FontWeights.SemiBold, orange);
            default:
                var root = new DockPanel { Margin = new Thickness(20) };
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                buttons.Children.Add(Theme.IconButton("\uE769", 18, 40, "Pause", () => { }));
                buttons.Children.Add(Theme.IconButton("\uE711", 16, 40, "Cancel", () => { }));
                buttons.Children.Add(Theme.TextButton("+1 min", () => { }));
                DockPanel.SetDock(buttons, Dock.Right);
                var time = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                time.Children.Add(Theme.Number("24:31", 34, FontWeights.Light, orange));
                time.Children.Add(Theme.Text("Sample timer", 11.5, FontWeights.Medium, Theme.Secondary));
                root.Children.Add(buttons.In(1));
                root.Children.Add(time.In(0));
                return root;
        }
    }
}

sealed class SampleAgent : LiveActivity
{
    public SampleAgent() : base("sample-agent", "Sample agent", 40)
    {
        IsActive = true;
        Tint = Theme.Terracotta;
    }

    public override CircleSide Side => CircleSide.Right;

    public override FrameworkElement CreateView(ViewSlot slot) => slot == ViewSlot.Trailing
        ? Theme.Number("3 min", 14, FontWeights.SemiBold)
        : Theme.Icon("\uE756", 16, Theme.Freeze(Theme.Terracotta));
}

/// Stands in for the downloads circle: left side, never in the middle.
sealed class SampleDownloads : LiveActivity
{
    public SampleDownloads() : base("sample-downloads", "Sample downloads", 20) => IsActive = true;

    public override CircleSide Side => CircleSide.Left;
    public override bool CircleOnly => true;

    public override FrameworkElement CreateView(ViewSlot slot) => Theme.Icon("\uE896", 16);
}
