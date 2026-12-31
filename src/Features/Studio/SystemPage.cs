using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ShourZnotch.Core;
using ShourZnotch.Features.Computer;

namespace ShourZnotch.Features.Studio;

/// One reading for the System page. Null = not measured (yet).
public sealed record SystemSample
{
    public double? Processor { get; init; }
    public double? GraphicsLoad { get; init; }
    public double GraphicsUsed { get; init; }
    public double GraphicsTotal { get; init; }
    public double MemoryUsed { get; init; }
    public double MemoryTotal { get; init; }
    public double CommitUsed { get; init; }
    public double CommitLimit { get; init; }
    public double? NetworkDown { get; init; }
    public double? NetworkUp { get; init; }
    public double DiskFree { get; init; }
    public double DiskTotal { get; init; }
    public IReadOnlyList<BluetoothInfo> Devices { get; init; } = Array.Empty<BluetoothInfo>();
}

/// The Panel page "system": processor, graphics, memory, network, disk and Bluetooth devices.
public sealed class SystemPageFeature : IslandFeature
{
    FeatureContext? _ctx;
    readonly List<SystemSampler> _samplers = new();

    public override string Id => "systempage";
    public override string Name => "System page";
    public override string Description => "A panel page showing processor, graphics, memory, network and disk space.";
    public override int Order => 105;
    public override bool EnabledByDefault => false;      // off until switched on in Settings

    public override void Start(FeatureContext context) => _ctx = context;
    public override void Stop()
    {
        foreach (var sampler in _samplers) sampler.Stop();
        _samplers.Clear();
        _ctx = null;
    }

    public override IEnumerable<PanelPage> GetPages()
    {
        var context = _ctx!;
        yield return Page(() =>
        {
            var view = new SystemPageView();
            var sampler = new SystemSampler(view, () => context.Services.Get<IBluetoothDevices>()?.Connected ?? Array.Empty<BluetoothInfo>(), context.Log);
            _samplers.Add(sampler);
            view.Loaded += (_, _) => { if (_ctx != null) sampler.Start(); };
            view.Unloaded += (_, _) => { if (!view.IsLoaded) sampler.Stop(); };
            return view;
        });
    }

    static PanelPage Page(Func<FrameworkElement> create) => new()
    {
        Id = "system", Title = "System", Glyph = "\uE9D9", Order = 60, Height = 330, Create = create,
    };

    public override IEnumerable<DemoScene> GetDemoScenes()
    {
        const double g = 1073741824;
        var full = new SystemSample
        {
            Processor = 37, GraphicsLoad = 82, GraphicsUsed = 3.4 * g, GraphicsTotal = 4 * g, MemoryUsed = 12.6 * g, MemoryTotal = 15.7 * g,
            CommitUsed = 27.1 * g, CommitLimit = 31.3 * g, NetworkDown = 3.4 * 1048576, NetworkUp = 210 * 1024, DiskFree = 86.2 * g, DiskTotal = 475 * g,
            Devices = new[] { new BluetoothInfo("Sample Headphones", 76), new BluetoothInfo("Sample Mouse", null) },
        };
        var starting = new SystemSample { MemoryUsed = 8.2 * g, MemoryTotal = 15.7 * g, CommitUsed = 17.9 * g, CommitLimit = 31.3 * g, GraphicsTotal = 4 * g, DiskFree = 86.2 * g, DiskTotal = 475 * g };
        FrameworkElement View(SystemSample s) { var v = new SystemPageView(); v.Show(s); return v; }
        yield return new DemoScene { Name = "system-page", State = IslandState.Panel, Page = Page(() => View(full)), MorphFrom = IslandState.Idle };
        yield return new DemoScene { Name = "system-page-starting", State = IslandState.Panel, Page = Page(() => View(starting)) };
    }
}

/// Reads the counters once a second, only between Start and Stop. One background loop owns the query.
sealed class SystemSampler(SystemPageView view, Func<IReadOnlyList<BluetoothInfo>> devices, Action<string> log)
{
    CancellationTokenSource? _stop;

    public bool Running => _stop != null;

    public void Start()
    {
        if (_stop != null) return;
        _stop = new CancellationTokenSource();
        var token = _stop.Token;
        _ = Task.Run(() => Loop(token));
    }

    public void Stop()
    {
        _stop?.Cancel();
        _stop = null;
    }

    async Task Loop(CancellationToken token)
    {
        nint query = 0;
        try
        {
            var nvidia = StudioInterop.FindNvidia();
            nint cpu = 0, engines = 0, graphics = 0, received = 0, sent = 0;
            if (StudioInterop.PdhOpenQueryW(null, 0, out query) == 0)
            {
                nint Add(string path) => StudioInterop.PdhAddEnglishCounterW(query, path, 0, out var counter) == 0 ? counter : 0;
                cpu = Add(@"\Processor Information(_Total)\% Processor Utility");
                if (nvidia is { } n)
                {
                    engines = Add(@"\GPU Engine(*)\Utilization Percentage");
                    graphics = Add($@"\GPU Adapter Memory({n.Luid}_phys_0)\Dedicated Usage");
                }
                received = Add(@"\Network Interface(*)\Bytes Received/sec");
                sent = Add(@"\Network Interface(*)\Bytes Sent/sec");
                // rates need two collections before they have a value
                StudioInterop.PdhCollectQueryData(query);
            }

            double? Value(nint counter) =>
                counter != 0 && StudioInterop.PdhGetFormattedCounterValue(counter, StudioInterop.PDH_FMT_DOUBLE, 0, out var v) == 0 && v.Status is 0 or 1 ? v.Double : null;

            bool rates = false;
            while (!token.IsCancellationRequested)
            {
                var (used, limit, physical, total) = MetricsReader.Memory();
                double disk = 0, diskTotal = 0;
                try
                {
                    var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\");
                    disk = drive.AvailableFreeSpace; diskTotal = drive.TotalSize;
                }
                catch (IOException) { }

                var sample = new SystemSample
                {
                    MemoryUsed = physical, MemoryTotal = total, CommitUsed = used, CommitLimit = limit,
                    DiskFree = disk, DiskTotal = diskTotal, GraphicsTotal = nvidia?.Bytes ?? 0, Devices = devices(),
                };

                if (query != 0 && StudioInterop.PdhCollectQueryData(query) == 0)
                {
                    sample = sample with { GraphicsUsed = Value(graphics) ?? 0 };
                    if (rates)
                    {
                        double? load = null;
                        if (engines != 0 && nvidia is { } n)
                            load = Math.Min(100, StudioInterop.ReadArray(engines)
                                .Where(i => i.Name.Contains(n.Luid, StringComparison.OrdinalIgnoreCase) && i.Name.Contains("engtype_3D", StringComparison.OrdinalIgnoreCase))
                                .Sum(i => i.Value));
                        sample = sample with
                        {
                            Processor = Value(cpu) is { } p ? Math.Min(100, p) : null,
                            GraphicsLoad = load,
                            NetworkDown = received != 0 ? StudioInterop.ReadArray(received).Sum(i => i.Value) : null,
                            NetworkUp = sent != 0 ? StudioInterop.ReadArray(sent).Sum(i => i.Value) : null,
                        };
                    }
                }

                var show = sample;
                _ = view.Dispatcher.InvokeAsync(() => { if (!token.IsCancellationRequested) view.Show(show); });
                await Task.Delay(1000, token);
                rates = true;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { log($"System page: {ex.Message}"); }
        finally { if (query != 0) StudioInterop.PdhCloseQuery(query); }
    }
}

/// 528 wide. Two by two tiles, then free disk space and the connected Bluetooth devices.
sealed class SystemPageView : StackPanel
{
    sealed class Tile
    {
        public required Border Root;
        public required TextBlock Value, Detail;
        public required Grid Bar;
    }

    readonly Tile _processor, _graphics, _memory, _network;
    readonly TextBlock _disk = StudioUi.Secondary("", 12);
    readonly Grid _diskBar = StudioUi.Bar(200, 6, 0, Theme.Primary);
    readonly StackPanel _devices = new() { Orientation = Orientation.Horizontal, Height = 30, Margin = new Thickness(4, 8, 0, 0) };
    string _deviceKey = "";

    public SystemSample? Last { get; private set; }

    public SystemPageView()
    {
        Width = 528;
        _processor = NewTile("\uE950", "Processor");
        _graphics = NewTile("\uE7F4", "Graphics");
        _memory = NewTile("\uE964", "Memory");
        _network = NewTile("\uE839", "Network");

        foreach (var (left, right) in new[] { (_processor, _graphics), (_memory, _network) })
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(left.Root);
            Grid.SetColumn(right.Root, 2);
            row.Children.Add(right.Root);
            Children.Add(row);
        }

        var disk = new DockPanel { Height = 20, Margin = new Thickness(4, 2, 4, 0) };
        var icon = Theme.Icon("\uEDA2", 13, Theme.Secondary);
        icon.Margin = new Thickness(0, 0, 8, 0);
        disk.Children.Add(icon);
        _diskBar.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(_diskBar, Dock.Right);
        disk.Children.Add(_diskBar);
        disk.Children.Add(_disk);
        Children.Add(disk);
        Children.Add(_devices);
    }

    static Tile NewTile(string glyph, string label)
    {
        var stack = new StackPanel { Margin = new Thickness(14, 8, 14, 9) };
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = Theme.Icon(glyph, 12, Theme.Secondary);
        icon.Margin = new Thickness(0, 0, 6, 0);
        head.Children.Add(icon);
        head.Children.Add(StudioUi.Secondary(label));
        stack.Children.Add(head);
        var value = Theme.Number("", 24, FontWeights.Light);
        stack.Children.Add(value);
        var detail = Theme.Number("", 11.5, FontWeights.Medium, Theme.Secondary);
        stack.Children.Add(detail);
        var bar = StudioUi.Bar(232, 4, 0, Theme.Primary);
        bar.HorizontalAlignment = HorizontalAlignment.Left;
        bar.Margin = new Thickness(0, 5, 0, 0);
        stack.Children.Add(bar);
        return new Tile { Root = new Border { Background = Theme.Fill, CornerRadius = new CornerRadius(16), Child = stack }, Value = value, Detail = detail, Bar = bar };
    }

    public void Show(SystemSample s)
    {
        Last = s;
        const string wait = "...";

        _processor.Value.Text = s.Processor is { } cpu ? StudioUi.Percent(cpu) : wait;
        _processor.Detail.Text = $"{Environment.ProcessorCount} logical cores";
        StudioUi.SetBar(_processor.Bar, (s.Processor ?? 0) / 100, Theme.Primary);

        if (s.GraphicsTotal > 0)
        {
            _graphics.Value.Text = s.GraphicsLoad is { } load ? StudioUi.Percent(load) : wait;
            _graphics.Detail.Text = $"{StudioUi.Gb(s.GraphicsUsed)} of {StudioUi.Gb(s.GraphicsTotal)} GB graphics memory";
            double full = s.GraphicsUsed / s.GraphicsTotal;
            StudioUi.SetBar(_graphics.Bar, full, full >= CrashGuard.GpuWarn / 100 ? StudioUi.Orange : Theme.Primary);
        }
        else
        {
            _graphics.Value.Text = "-";
            _graphics.Detail.Text = "No NVIDIA graphics found";
            StudioUi.SetBar(_graphics.Bar, 0, Theme.Primary);
        }

        _memory.Value.Text = s.MemoryTotal > 0 ? $"{StudioUi.Gb(s.MemoryUsed)} / {StudioUi.Gb(s.MemoryTotal)} GB" : wait;
        _memory.Detail.Text = $"in use. Committed {StudioUi.Gb(s.CommitUsed)} of {StudioUi.Gb(s.CommitLimit)} GB";
        double committed = s.CommitLimit > 0 ? s.CommitUsed / s.CommitLimit : 0;
        StudioUi.SetBar(_memory.Bar, committed, committed >= CrashGuard.CommitCritical / 100 ? StudioUi.Red : committed >= CrashGuard.CommitWarn / 100 ? StudioUi.Orange : Theme.Primary);

        _network.Value.Text = s.NetworkDown is { } down ? StudioUi.Rate(down) : wait;
        _network.Detail.Text = s.NetworkUp is { } up ? $"down. Up {StudioUi.Rate(up)}" : "down";
        _network.Bar.Visibility = Visibility.Hidden;

        _disk.Text = s.DiskTotal > 0 ? $"C: {StudioUi.Gb(s.DiskFree)} GB free of {StudioUi.Gb(s.DiskTotal)} GB" : "";
        StudioUi.SetBar(_diskBar, s.DiskTotal > 0 ? 1 - s.DiskFree / s.DiskTotal : 0, s.DiskTotal > 0 && s.DiskFree / s.DiskTotal < 0.1 ? StudioUi.Orange : Theme.Primary);

        ShowDevices(s.Devices);
    }

    void ShowDevices(IReadOnlyList<BluetoothInfo> devices)
    {
        var key = string.Join("|", devices.Select(d => $"{d.Name}:{d.Battery}"));
        if (key == _deviceKey) return;
        _deviceKey = key;
        _devices.Children.Clear();
        double room = 520;
        int shown = 0;
        foreach (var device in devices)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var icon = Theme.Icon("\uE702", 12, Theme.Secondary);
            icon.Margin = new Thickness(0, 0, 6, 0);
            row.Children.Add(icon);
            var name = Theme.Text(device.Name, 12, FontWeights.Normal);
            name.MaxWidth = 140;
            row.Children.Add(name);
            if (device.Battery is { } battery)
            {
                var level = Theme.Number($"{battery}%", 12, FontWeights.SemiBold, battery <= 20 ? StudioUi.Orange : StudioUi.Green);
                level.Margin = new Thickness(6, 0, 0, 0);
                row.Children.Add(level);
            }
            var chip = new Border { Background = Theme.Fill, CornerRadius = new CornerRadius(14), Padding = new Thickness(10, 0, 10, 0), Height = 28, Margin = new Thickness(0, 0, 6, 0), Child = row };
            chip.Measure(new Size(double.PositiveInfinity, 30));
            if (chip.DesiredSize.Width > room - (devices.Count - shown > 1 ? 40 : 0)) break;
            room -= chip.DesiredSize.Width;
            _devices.Children.Add(chip);
            shown++;
        }
        if (shown < devices.Count)
        {
            var more = StudioUi.Secondary($"+{devices.Count - shown}", 12);
            _devices.Children.Add(more);
        }
    }
}
