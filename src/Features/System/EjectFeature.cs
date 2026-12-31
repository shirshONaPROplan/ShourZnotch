using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ShourZnotch.Core;
using ShourZnotch.Features.Studio;

namespace ShourZnotch.Features.Computer;

/// While a USB stick is in, a small mark; a press opens a card with an Eject button for each stick.
public sealed class EjectFeature : IslandFeature
{
    const string Key = "eject", Glyph = "\uE88E";

    FeatureContext? _ctx;
    EjectActivity? _activity;
    IDisposable? _hook;
    DispatcherTimer? _settle;

    // test seams
    internal Func<List<Stick>> Find = StickDrives.Find;
    internal Func<Stick, bool> Eject = StickDrives.Eject;

    public override string Id => Key;
    public override string Name => "Safe to unplug";
    public override string Description => "A mark while a USB stick is in. Press it to eject before you pull the stick out.";
    public override int Order => 246;

    public override void Start(FeatureContext context)
    {
        _ctx = context;
        _activity = new EjectActivity(stick => _ = Remove(stick));
        context.Activities.Register(_activity);
        // Windows says when a drive letter comes or goes; a second later the drive can be read
        _settle = new DispatcherTimer(DispatcherPriority.Normal, context.Dispatcher) { Interval = TimeSpan.FromSeconds(1.2) };
        _settle.Tick += (_, _) => { _settle!.Stop(); _ = Scan(); };
        _hook = context.Island.AddMessageHook((message, wParam, _) =>
        {
            if (message == 0x219 /* WM_DEVICECHANGE */ && wParam is 0x8000 or 0x8004) { _settle?.Stop(); _settle?.Start(); }
        });
        _settle.Start();                 // a stick that is in already
    }

    public override void Stop()
    {
        _hook?.Dispose(); _hook = null;
        _settle?.Stop(); _settle = null;
        _ctx?.Island.SetMark(Key, null);
        if (_activity != null) _ctx?.Activities.Unregister(_activity);
        _activity = null;
        _ctx = null;
    }

    internal async Task Scan()
    {
        var context = _ctx;
        if (context == null) return;
        try
        {
            var found = await Task.Run(Find);
            if (ReferenceEquals(context, _ctx)) Show(found);
        }
        catch (Exception ex) { context.Log($"Safe to unplug: {ex.GetType().Name}"); }
    }

    void Show(IReadOnlyList<Stick> sticks)
    {
        if (_ctx == null || _activity == null) return;
        _activity.Show(sticks);
        var activity = _activity;
        // it stays as long as the stick does, so it does not keep the island solid over Chrome
        _ctx.Island.SetMark(Key, sticks.Count == 0 ? null
            : new IslandMark(Glyph, Colors.White, () => _ctx?.Island.Open(activity), 9, FadesOverChrome: true));
    }

    internal async Task Remove(Stick stick)
    {
        var context = _ctx;
        if (context == null || _activity == null) return;
        _activity.Busy(stick);
        bool safe;
        try
        {
            // the letter must still be the same stick
            safe = await Task.Run(() => Find().Contains(stick) && Eject(stick));
        }
        catch (Exception ex) { context.Log($"Safe to unplug: {ex.GetType().Name}"); safe = false; }
        if (!ReferenceEquals(context, _ctx) || _activity == null) return;
        context.Log(safe ? "USB stick ejected" : "USB stick still in use");
        if (safe)
        {
            context.Island.Collapse();            // before the card's activity ends, so that no other card takes its place
            Show(_activity.Sticks.Where(s => s.Device != stick.Device).ToList());
        }
        else _activity.Busy(null);
        context.Island.ShowBeside(safe ? new SideNote(TickArt.Glyph, "Safe to unplug") : new SideNote("\uE7BA", "Still in use"));
    }

    public override IEnumerable<DemoScene> GetDemoScenes()
    {
        var activity = new EjectActivity(_ => { });
        activity.Show(new[] { new Stick('E', "SANDISK", "sample") });
        yield return new DemoScene { Name = "eject-mark", State = IslandState.Idle, Marks = new Dictionary<string, IslandMark> { [Key] = new(Glyph, Colors.White, () => { }, 9, true) } };
        yield return new DemoScene { Name = "eject-card", State = IslandState.Expanded, Attached = activity };
        yield return new DemoScene { Name = "eject-safe", State = IslandState.Idle, Beside = new SideNote(TickArt.Glyph, "Safe to unplug") };
    }
}

/// The card: one row for each stick. It is nowhere on the island until the mark opens it.
sealed class EjectActivity : LiveActivity
{
    readonly Action<Stick> _eject;
    readonly List<Action> _views = new();
    Stick? _busy;

    public EjectActivity(Action<Stick> eject) : base("eject", "Safe to unplug", 30) => _eject = eject;

    public IReadOnlyList<Stick> Sticks { get; private set; } = Array.Empty<Stick>();
    public override CircleSide Side => CircleSide.None;
    public override Size ExpandedSize => new(371, Math.Max(84, 36 + 40 * Sticks.Count));

    public void Show(IReadOnlyList<Stick> sticks)
    {
        _busy = null;
        bool resize = sticks.Count != Sticks.Count;
        Sticks = sticks;
        foreach (var update in _views) update();
        if (IsActive != sticks.Count > 0) IsActive = sticks.Count > 0;
        else if (resize && IsActive) RaiseChanged();
    }

    public void Busy(Stick? stick)
    {
        _busy = stick;
        foreach (var update in _views) update();
    }

    public override FrameworkElement CreateView(ViewSlot slot)
    {
        if (slot != ViewSlot.Expanded) return Theme.Icon("\uE88E", 16);
        var rows = new StackPanel { Margin = new Thickness(22, 0, 18, 0), VerticalAlignment = VerticalAlignment.Center };
        void Fill()
        {
            rows.Children.Clear();
            foreach (var stick in Sticks)
            {
                var row = new DockPanel { Height = 40 };
                var button = Theme.TextButton(_busy == stick ? "Ejecting..." : "Eject", () => _eject(stick), StudioUi.Blue);
                button.IsEnabled = _busy == null;
                DockPanel.SetDock(button, Dock.Right);
                row.Children.Add(button);
                var icon = Theme.Icon("\uE88E", 18);
                icon.Margin = new Thickness(0, 0, 12, 0);
                DockPanel.SetDock(icon, Dock.Left);
                row.Children.Add(icon);
                var name = Theme.Text($"{stick.Name} ({stick.Letter}:)", 14, FontWeights.SemiBold);
                name.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(name);
                rows.Children.Add(row);
            }
        }
        _views.Add(Fill);
        Fill();
        return rows;
    }
}
