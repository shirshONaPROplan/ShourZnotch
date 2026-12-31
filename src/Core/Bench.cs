using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace ShourZnotch.Core;

/// --bench: the real window on the primary monitor, morphing Compact and Expanded for 8 seconds.
/// The times are those of WPF's frame callbacks, not of frames seen on the glass.
static class Bench
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool EnumDisplaySettingsW(string? device, int mode, ref DevMode data);

    [StructLayout(LayoutKind.Explicit, Size = 220, CharSet = CharSet.Unicode)]
    struct DevMode
    {
        [FieldOffset(68)] public ushort Size;
        [FieldOffset(184)] public uint Frequency;
    }

    /// --bench file --hold scene: keeps one sample scene on screen for 12 s and measures what that costs
    /// (bars and dots moving, nothing morphing).
    public static void Hold(Application application, string file, string name)
    {
        var scene = DemoScenes.Sources().SelectMany(s => s.Get()).First(s => s.Name == name);
        var window = new IslandWindow();
        window.Show();
        DemoScenes.Prepare(window.Surface, scene);
        window.Surface.Apply(DemoScenes.StateFor(scene, IslandLook.Pill, scene.State));
        var process = Process.GetCurrentProcess();
        TimeSpan cpu = default;
        var clock = new Stopwatch();
        var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) =>
        {
            var now = Usage.Of(process);
            if (!clock.IsRunning)
            {
                cpu = now.Processor; clock.Start();
                timer.Interval = TimeSpan.FromSeconds(10);
                return;
            }
            timer.Stop();
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
            File.WriteAllText(file, $"{name}: {Usage.Percent(now.Processor - cpu, clock.Elapsed):0.000}% of the processor, "
                + $"{now.CommittedMb:0.0} MB committed, {now.PrivateWorkingSetMb:0.0} MB private working set");
            window.Quit();
            application.Shutdown();
        };
        timer.Start();
    }

    /// panel: morph between Compact and the big panel instead of Expanded (the heaviest animation).
    public static void Start(Application application, string file, bool panel = false)
    {
        var window = new IslandWindow();
        window.Show();
        var surface = window.Surface;
        var music = new SampleMusic();
        var expanded = false;
        var page = new PanelPage
        {
            Id = "bench", Title = "Panel", Glyph = "\uE950", Order = 1, Height = 340,
            Create = () =>
            {
                var rows = new System.Windows.Controls.StackPanel { Margin = new Thickness(8) };
                for (int i = 0; i < 6; i++) rows.Children.Add(Theme.Text("A line of text in the panel " + i, 14, FontWeights.SemiBold));
                return rows;
            },
        };
        if (panel) surface.SetPages(new[] { page });
        SurfaceState State() => new()
        {
            State = expanded ? (panel ? IslandState.Panel : IslandState.Expanded) : IslandState.Compact,
            Page = panel && expanded ? page : null,
            Look = IslandLook.Pill,
            Attached = music,
        };
        surface.Apply(State());
        surface.Preload(music);

        var process = Process.GetCurrentProcess();
        var frames = new List<double>();
        var moving = new List<double>();
        bool wasMoving = false;
        var clock = new Stopwatch();
        TimeSpan last = default, cpuStart = default;
        bool recording = false;
        int callbacks = 0, toggles = 0;
        double firstWorst = 0;

        void OnRendering(object? sender, EventArgs e)
        {
            var now = ((RenderingEventArgs)e).RenderingTime;
            if (!recording) { last = now; return; }
            callbacks++;
            if (now == last) return;
            double ms = (now - last).TotalMilliseconds;
            frames.Add(ms);
            // the clock runs only while the island is in motion
            if (FrameClock.IsRunning || wasMoving) moving.Add(ms);
            wasMoving = FrameClock.IsRunning;
            if (toggles <= 1) firstWorst = Math.Max(firstWorst, ms);
            last = now;
        }
        CompositionTarget.Rendering += OnRendering;

        var toggle = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(500) };
        toggle.Tick += (_, _) =>
        {
            if (clock.Elapsed.TotalSeconds >= 8)
            {
                toggle.Stop();
                CompositionTarget.Rendering -= OnRendering;
                Write(file, frames, moving, callbacks, toggles, firstWorst, clock.Elapsed, process.TotalProcessorTime - cpuStart);
                window.Quit();
                application.Shutdown();
                return;
            }
            expanded = !expanded;
            toggles++;
            surface.Apply(State());
        };

        // let the window appear before anything is measured
        var warm = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(1) };
        warm.Tick += (_, _) =>
        {
            warm.Stop();
            process.Refresh();
            cpuStart = process.TotalProcessorTime;
            clock.Start();
            recording = true;
            toggle.Start();
        };
        warm.Start();
    }

    static void Write(string file, List<double> frames, List<double> moving, int callbacks, int toggles, double firstWorst, TimeSpan wall, TimeSpan cpu)
    {
        var sorted = frames.OrderBy(f => f).ToList();
        double At(double q) => sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)(q * sorted.Count))];
        var mode = new DevMode { Size = 220 };
        uint hz = EnumDisplaySettingsW(null, -1 /* current */, ref mode) ? mode.Frequency : 0;

        var text = new StringBuilder();
        text.AppendLine($"frames: {frames.Count} over {wall.TotalSeconds:0.00} s, {toggles} morphs between Compact and Expanded");
        text.AppendLine($"average: {(frames.Count == 0 ? 0 : frames.Average()):0.00} ms");
        text.AppendLine($"median: {At(0.5):0.00} ms");
        text.AppendLine($"95%: {At(0.95):0.00} ms");
        text.AppendLine($"99%: {At(0.99):0.00} ms");
        text.AppendLine($"worst: {At(1):0.00} ms (during the first expand: {firstWorst:0.00} ms)");
        text.AppendLine($"frames over 20 ms: {frames.Count(f => f > 20)}, over 34 ms: {frames.Count(f => f > 34)}");
        var inMotion = moving.OrderBy(f => f).ToList();
        if (inMotion.Count > 0)
            text.AppendLine($"while moving: {inMotion.Count} frames, average {inMotion.Average():0.00} ms, 95% {inMotion[(int)(0.95 * inMotion.Count)]:0.00} ms, worst {inMotion[^1]:0.00} ms, over 20 ms: {inMotion.Count(f => f > 20)}");
        text.AppendLine($"callbacks per second: {callbacks / wall.TotalSeconds:0.0}");
        text.AppendLine($"CPU: {100 * cpu.TotalSeconds / wall.TotalSeconds:0.0}% of one core ({100 * cpu.TotalSeconds / wall.TotalSeconds / Environment.ProcessorCount:0.0}% of the whole processor)");
        text.AppendLine($"primary display refresh: {hz} Hz, WPF render tier {RenderCapability.Tier >> 16}");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        File.WriteAllText(file, text.ToString());
    }
}
