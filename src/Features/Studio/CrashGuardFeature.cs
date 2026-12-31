using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ShourZnotch.Core;

namespace ShourZnotch.Features.Studio;

public sealed class CrashGuardSettings
{
    public const string Section = "crashguard";
    public static readonly string[] Defaults = { "Revit", "D5Lite", "D5LiteWorkflowCli", "d5_immerse", "d5_render" };
    /// Exact process names. Null = the defaults.
    public List<string>? Programs { get; set; }
    public IReadOnlyList<string> Names() => Programs ?? (IReadOnlyList<string>)Defaults;
}

/// Watches committed memory and graphics memory while Revit or D5 is running, and warns before they run out.
public sealed class CrashGuardFeature : IslandFeature
{
    const string AlertKey = "crashguard-critical";

    FeatureContext? _ctx;
    CrashGuardActivity? _activity;
    CrashGuard _guard = new();
    CancellationTokenSource? _stop;
    CrashGuardSettings _settings = new();

    // test seam: made-up readings and shorter waits. Null = read this computer.
    internal Func<MemoryReading>? ReadMemory = null;
    internal Func<IReadOnlyList<WatchedProgram>>? FindPrograms = null;
    internal Func<DateTime> Clock = () => DateTime.UtcNow;
    internal TimeSpan IdleWait = TimeSpan.FromSeconds(15), BusyWait = TimeSpan.FromSeconds(3);
    /// Number of memory samples taken (stays 0 while no watched program runs).
    internal int Samples;

    public override string Id => "crashguard";
    public override string Name => "Crash warning";
    public override string Description => "Warns you when Revit or D5 are close to running out of memory.";
    public override int Order => 100;

    public override void Start(FeatureContext context)
    {
        _ctx = context;
        _guard = new CrashGuard();
        _settings = context.Settings.Get<CrashGuardSettings>(CrashGuardSettings.Section);
        _activity = new CrashGuardActivity(() => StudioUi.Launch("taskmgr.exe", "", context.Log));
        context.Activities.Register(_activity);
        _stop = new CancellationTokenSource();
        var token = _stop.Token;
        _ = Task.Run(() => Loop(token));
    }

    public override void Stop()
    {
        _stop?.Cancel();
        _stop = null;
        _ctx?.Activities.Dismiss(AlertKey);
        if (_activity != null) _ctx?.Activities.Unregister(_activity);
        _activity = null;
        _ctx = null;
    }

    /// One background loop owns the graphics query from start to end. Every 15 s it looks for a watched
    /// program; only while one runs it samples, every 3 s.
    async Task Loop(CancellationToken token)
    {
        GpuMemoryReader? gpu = null;
        bool busy = false;
        try
        {
            while (!token.IsCancellationRequested)
            {
                var wait = IdleWait;
                try
                {
                    var programs = FindPrograms?.Invoke() ?? MetricsReader.Running(_settings.Names().ToArray());
                    if (programs.Count == 0)
                    {
                        if (busy) { busy = false; gpu?.Dispose(); gpu = null; Publish(token, () => Clear()); }
                    }
                    else
                    {
                        busy = true;
                        wait = BusyWait;
                        MemoryReading reading;
                        if (ReadMemory != null) reading = ReadMemory();
                        else
                        {
                            gpu ??= new GpuMemoryReader();
                            var (used, limit, _, _) = MetricsReader.Memory();
                            double graphics = gpu.Used();
                            reading = new MemoryReading(used, limit, graphics, gpu.Total);
                        }
                        Interlocked.Increment(ref Samples);
                        var now = Clock();
                        // looked up only while something is being warned about
                        var largest = _warning ? MetricsReader.Largest() : null;
                        Publish(token, () => Apply(reading, programs, now, largest));
                    }
                }
                catch (Exception ex) { _ctx?.Log($"Crash warning: {ex.Message}"); }
                await Task.Delay(wait, token);
            }
        }
        catch (OperationCanceledException) { }
        finally { gpu?.Dispose(); }
    }

    void Publish(CancellationToken token, Action action) => _ctx?.Ui(() => { if (!token.IsCancellationRequested) action(); });

    void Clear()
    {
        _guard.Reset();
        _activity?.Show(null);
        _ctx?.Island.SetMark(MarkKey, null);
        _ctx?.Activities.Dismiss(AlertKey);
    }

    volatile bool _warning;

    void Apply(MemoryReading reading, IReadOnlyList<WatchedProgram> programs, DateTime now, WatchedProgram? largest = null)
    {
        if (_ctx == null || _activity == null) return;
        var before = _guard.Level;
        bool alert = _guard.Sample(reading, now);
        _warning = _guard.Level != GuardLevel.Normal;
        if (_guard.Level != before)
            _ctx.Log($"Crash warning: {_guard.Level} (committed {reading.CommitPercent:0}%, graphics memory {reading.GpuPercent:0}%)");

        _activity.Show(_guard.Level == GuardLevel.Normal ? null
            : new CrashStatus(_guard.Level, _guard.CommitLevel, reading, programs.Select(p => p.Name).ToArray(), largest));

        // the first level only marks the island; the middle is for the critical one
        _ctx.Island.SetMark(MarkKey, _guard.Level == GuardLevel.Warning ? Mark(() => { if (_activity != null) _ctx?.Island.Open(_activity); }) : null);

        // a critical alert does not expire while a program is full screen, so take it back once it is out of date
        if (before == GuardLevel.Critical && _guard.Level != GuardLevel.Critical) _ctx.Activities.Dismiss(AlertKey);
        if (alert) _ctx.Activities.Post(CriticalAlert(reading, programs));
    }

    const string MarkKey = "memory";
    static IslandMark Mark(Action open) => new("\uE7BA", Theme.Orange, open, 1);

    static IslandAlert CriticalAlert(MemoryReading reading, IReadOnlyList<WatchedProgram> programs)
    {
        var largest = programs.OrderByDescending(p => p.PrivateBytes).FirstOrDefault();
        var detail = $"{StudioUi.Gb(reading.CommitFree)} GB left";
        if (largest != null) detail += $". {largest.Name} uses {StudioUi.Gb(largest.PrivateBytes)} GB";
        return new IslandAlert
        {
            Key = AlertKey,
            Shape = AlertShape.Expanded,
            Size = new Size(371, 104),
            Duration = TimeSpan.FromSeconds(6),
            Priority = 100,
            Tint = Theme.Red,
            ShowKeyLine = true,
            Expanded = () =>
            {
                var root = new Grid { Margin = new Thickness(24, 0, 20, 0) };
                root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                root.ColumnDefinitions.Add(new ColumnDefinition());
                var icon = Theme.Icon("\uE7BA", 30, StudioUi.Red);
                icon.Margin = new Thickness(0, 0, 16, 0);
                root.Children.Add(icon.In(0));
                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                text.Children.Add(Theme.Text("Memory almost full.", 16, FontWeights.SemiBold));
                text.Children.Add(Theme.Text("Save your work now.", 16, FontWeights.SemiBold, StudioUi.Red));
                var small = StudioUi.Secondary(detail, 12);
                small.Margin = new Thickness(0, 3, 0, 0);
                text.Children.Add(small);
                Grid.SetColumn(text, 1);
                root.Children.Add(text.In(0));
                return root;
            },
        };
    }

    public override FrameworkElement CreateSettingsView(FeatureContext context)
    {
        var s = context.Settings.Get<CrashGuardSettings>(CrashGuardSettings.Section);
        var box = new TextBox { Text = string.Join(", ", s.Names()), TextWrapping = TextWrapping.Wrap, AcceptsReturn = false };
        void Commit()
        {
            var names = box.Text.Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(n => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n[..^4] : n)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var next = names.Count == 0 || names.SequenceEqual(CrashGuardSettings.Defaults) ? null : names;
            if (next == null ? s.Programs == null : s.Programs != null && next.SequenceEqual(s.Programs)) return;
            s.Programs = next;
            context.Settings.Save(CrashGuardSettings.Section);
            box.Text = string.Join(", ", s.Names());
        }
        box.LostFocus += (_, _) => Commit();
        box.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Commit(); };

        TextBlock Note(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Opacity = 0.75, Margin = new Thickness(0, 6, 0, 0) };
        return SettingsUi.Section("Programs to watch",
            box,
            Note("Program names as Task Manager shows them on its Details tab, without .exe, separated by commas. Leave empty to go back to the usual list."),
            Note("Orange at 85% of committed memory, or when graphics memory stays above 92%. Red at 93% or with under 1.5 GB left."),
            Note("This can only warn you. It cannot stop a crash, and it never closes your programs."));
    }

    public override IEnumerable<DemoScene> GetDemoScenes()
    {
        const double g = 1073741824;
        var programs = new[] { "D5Lite", "Revit" };
        CrashGuardActivity Make(GuardLevel level, GuardLevel commit, double used, double graphics)
        {
            var a = new CrashGuardActivity(() => { });
            a.Show(new CrashStatus(level, commit, new MemoryReading(used * g, 31.3 * g, graphics * g, 4.0 * g), programs, new WatchedProgram("chrome", 4.1 * g)));
            return a;
        }
        yield return new DemoScene { Name = "crash-warning-mark", State = IslandState.Idle, Marks = new Dictionary<string, IslandMark> { [MarkKey] = Mark(() => { }) } };
        yield return new DemoScene { Name = "crash-warning-expanded", State = IslandState.Expanded, Attached = Make(GuardLevel.Warning, GuardLevel.Warning, 27.5, 3.1), MorphFrom = IslandState.Compact };
        yield return new DemoScene { Name = "crash-graphics-expanded", State = IslandState.Expanded, Attached = Make(GuardLevel.Warning, GuardLevel.Normal, 22.3, 3.85) };
        yield return new DemoScene { Name = "crash-critical-compact", State = IslandState.Compact, Attached = Make(GuardLevel.Critical, GuardLevel.Critical, 30.1, 3.9) };
        yield return new DemoScene { Name = "crash-critical-expanded", State = IslandState.Expanded, Attached = Make(GuardLevel.Critical, GuardLevel.Critical, 30.1, 3.9) };
        yield return new DemoScene
        {
            Name = "crash-critical-alert", State = IslandState.AlertExpanded, MorphFrom = IslandState.Idle,
            Alert = CriticalAlert(new MemoryReading(30.1 * g, 31.3 * g, 3.9 * g, 4 * g), new[] { new WatchedProgram("D5Lite", 9.8 * g), new WatchedProgram("Revit", 4.2 * g) }),
        };
    }
}

sealed record CrashStatus(GuardLevel Level, GuardLevel CommitLevel, MemoryReading Reading, IReadOnlyList<string> Programs, WatchedProgram? Largest = null);

sealed class CrashGuardActivity : LiveActivity
{
    readonly Action _taskManager;
    CrashStatus? _status;
    readonly List<Action<CrashStatus>> _views = new();

    public CrashGuardActivity(Action taskManager) : base("crashguard", "Memory warning", 70)
    {
        _taskManager = taskManager;
        Tint = Theme.Orange;
    }

    public override bool ShowKeyLine => true;
    /// Below critical it is not on the island at all: its mark is, and a press on that opens this card.
    public override CircleSide Side => _status?.Level == GuardLevel.Critical ? CircleSide.Either : CircleSide.None;
    public override Size ExpandedSize => new(371, (_both ? 160 : 130) + (_status?.Largest != null ? 18 : 0));
    bool _both;       // memory and graphics are both high

    /// Null = nothing to warn about.
    public void Show(CrashStatus? status)
    {
        if (status == null) { IsActive = false; return; }
        _status = status;
        bool critical = status.Level == GuardLevel.Critical;
        int priority = critical ? 100 : 70;
        var tint = critical ? Theme.Red : Theme.Orange;
        bool both = status.CommitLevel != GuardLevel.Normal && status.Reading.GpuPercent >= CrashGuard.GpuWarn;
        bool changed = priority != Priority || tint != Tint || both != _both;
        _both = both;
        Priority = priority;
        Tint = tint;
        foreach (var update in _views) update(status);
        if (!IsActive) IsActive = true;
        else if (changed) RaiseChanged();
    }

    static Brush Colour(CrashStatus s) => s.Level == GuardLevel.Critical ? StudioUi.Red : StudioUi.Orange;

    /// The number that set the warning off.
    static string Headline(CrashStatus s) =>
        StudioUi.Percent(Math.Floor(s.CommitLevel == GuardLevel.Normal ? s.Reading.GpuPercent : s.Reading.CommitPercent));

    void Bind(Action<CrashStatus> update)
    {
        _views.Add(update);
        if (_status != null) update(_status);
    }

    public override FrameworkElement CreateView(ViewSlot slot)
    {
        switch (slot)
        {
            case ViewSlot.Leading or ViewSlot.Minimal:
            {
                var icon = Theme.Icon("\uE7BA", 16);
                Bind(s => icon.Foreground = Colour(s));
                return icon;
            }
            case ViewSlot.Trailing:
            {
                var number = Theme.Number("", 14, FontWeights.SemiBold);
                Bind(s => { number.Text = Headline(s); number.Foreground = Colour(s); });
                return number;
            }
            default:
                return Expanded();
        }
    }

    FrameworkElement Expanded()
    {
        var root = new StackPanel { Margin = new Thickness(22, 18, 22, 20) };

        var title = Theme.Text("", 15, FontWeights.SemiBold);
        root.Children.Add(title.In(0));

        (FrameworkElement Row, TextBlock Value, Grid Bar) MemoryRow(string label)
        {
            var row = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            var line = new DockPanel();
            var value = Theme.Number("", 11.5, FontWeights.Medium, Theme.Secondary);
            DockPanel.SetDock(value, Dock.Right);
            line.Children.Add(value);
            line.Children.Add(StudioUi.Secondary(label));
            row.Children.Add(line);
            var bar = StudioUi.Bar(327, 6, 0, Theme.Primary);
            bar.Margin = new Thickness(0, 3, 0, 0);
            row.Children.Add(bar);
            return (row, value, bar);
        }

        var memory = MemoryRow("Memory");
        var graphics = MemoryRow("Graphics");
        root.Children.Add(memory.Row.In(1));
        root.Children.Add(graphics.Row.In(1));

        var bottom = new DockPanel { Margin = new Thickness(0, 7, 0, 0), LastChildFill = false };
        var button = Theme.TextButton("Open Task Manager", _taskManager);
        button.Margin = new Thickness(10, 0, 0, 0);
        DockPanel.SetDock(button, Dock.Right);
        bottom.Children.Add(button);
        var using_ = StudioUi.Secondary("", 12);
        using_.Margin = new Thickness(0, 6, 0, 0);
        root.Children.Add(using_.In(2));
        root.Children.Add(bottom.In(2));

        Bind(s =>
        {
            var r = s.Reading;
            if (s.Level == GuardLevel.Critical)
            {
                title.Text = "Memory almost full. Save your work now.";
            }
            else if (s.CommitLevel == GuardLevel.Normal)
            {
                title.Text = "Graphics memory is full";
            }
            else
            {
                title.Text = "Memory is running low";
            }
            title.Foreground = Colour(s);
            using_.Text = s.Largest is { } top ? $"{top.Name} uses {StudioUi.Gb(top.PrivateBytes)} GB" : "";
            using_.Visibility = s.Largest != null ? Visibility.Visible : Visibility.Collapsed;

            memory.Value.Text = $"{StudioUi.Gb(r.CommitUsed)} of {StudioUi.Gb(r.CommitLimit)} GB";
            var memoryBrush = s.CommitLevel == GuardLevel.Critical ? StudioUi.Red : s.CommitLevel == GuardLevel.Warning ? StudioUi.Orange : Theme.Primary;
            StudioUi.SetBar(memory.Bar, r.CommitPercent / 100, memoryBrush);

            memory.Row.Visibility = s.CommitLevel != GuardLevel.Normal ? Visibility.Visible : Visibility.Collapsed;
            graphics.Row.Visibility = r.GpuTotal > 0 && r.GpuPercent >= CrashGuard.GpuWarn ? Visibility.Visible : Visibility.Collapsed;
            graphics.Value.Text = $"{StudioUi.Gb(r.GpuUsed)} of {StudioUi.Gb(r.GpuTotal)} GB";
            StudioUi.SetBar(graphics.Bar, r.GpuPercent / 100, r.GpuPercent >= CrashGuard.GpuWarn ? StudioUi.Orange : Theme.Primary);
        });
        return root;
    }
}
