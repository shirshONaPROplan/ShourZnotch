using System.Windows.Threading;
using Microsoft.Win32;
using ShourZnotch.Core;

namespace ShourZnotch.Features.Computer;

/// When to say what about the battery. Nothing is said about the state found at the start.
sealed class PowerRules
{
    bool _plugged, _told20, _told10;

    public PowerRules(bool plugged, int percent)
    {
        _plugged = plugged;
        if (!plugged) { _told20 = percent <= 20; _told10 = percent <= 10; }
    }

    /// True if the charger was just connected or removed.
    public bool SourceChanged(bool plugged)
    {
        if (plugged == _plugged) return false;
        _plugged = plugged;
        if (plugged) _told20 = _told10 = false;
        return true;
    }

    /// 20 or 10 when that warning is due now, else 0. Each is given once until the charger is connected again.
    public int Low(int percent)
    {
        if (_plugged || percent is < 0 or > 100) return 0;
        if (percent <= 10 && !_told10) { _told10 = _told20 = true; return 10; }
        if (percent <= 20 && !_told20) { _told20 = true; return 20; }
        return 0;
    }
}

public sealed class PowerFeature : IslandFeature
{
    static readonly Guid BatteryPercentage = new("A7AD8041-B45A-4CAE-87A3-EECBB468A9E1");

    FeatureContext? _ctx;
    PowerRules? _rules;
    DispatcherTimer? _settle, _bolt;
    PowerModeChangedEventHandler? _handler;
    PowerSettingListener? _listener;

    public override string Id => "power";
    public override string Name => "Charging and battery";
    public override string Description => "A bolt beside the time when the charger goes in, and a warning when the battery is low.";
    public override int Order => 200;

    public override void Start(FeatureContext context)
    {
        _ctx = context;
        if (PowerStatus.Read() is not { HasBattery: true } now) return;     // a desktop computer: nothing to report
        _rules = new PowerRules(now.Plugged, now.Percent);

        // Windows reports the change a moment before the values are right
        _settle = new DispatcherTimer(DispatcherPriority.Normal, context.Dispatcher) { Interval = TimeSpan.FromMilliseconds(500) };
        _settle.Tick += (_, _) => { _settle?.Stop(); Log.Try("power", Check); };
        _handler = (_, e) =>
        {
            if (e.Mode is PowerModes.StatusChange or PowerModes.Resume) context.Ui(() => { _settle?.Stop(); _settle?.Start(); });
        };
        SystemEvents.PowerModeChanged += _handler;
        _listener = new PowerSettingListener(context.Island, BatteryPercentage, percent => context.Ui(() => Low(percent)));
    }

    public override void Stop()
    {
        if (_handler != null) SystemEvents.PowerModeChanged -= _handler;
        _handler = null;
        _listener?.Dispose(); _listener = null;
        _settle?.Stop(); _settle = null;
        if (_bolt != null) Source(false);
        _bolt = null;
        _rules = null;
        _ctx = null;
    }

    void Check()
    {
        if (_ctx == null || _rules == null || PowerStatus.Read() is not { HasBattery: true } now) return;
        if (_rules.SourceChanged(now.Plugged))
        {
            _ctx.Log($"Power: {(now.Plugged ? "plugged in" : "unplugged")} at {now.Percent}%");
            Source(now.Plugged);
        }
        Low(now.Percent);
    }

    /// A bolt for a moment when the charger goes in; nothing when it comes out.
    internal void Source(bool plugged)
    {
        if (_ctx == null) return;
        if (_bolt == null)
        {
            _bolt = new DispatcherTimer(DispatcherPriority.Normal, _ctx.Dispatcher) { Interval = TimeSpan.FromSeconds(5) };
            _bolt.Tick += (_, _) => { _bolt!.Stop(); _ctx?.Island.SetMark("charging", null); };
            _bolt.Stop();
        }
        _bolt.Stop();
        _ctx.Island.SetMark("charging", plugged ? Bolt : null);
        if (plugged) _bolt.Start();
    }

    static readonly IslandMark Bolt = new("\uE945", Theme.Green, Rank: 3);

    void Low(int percent)
    {
        if (_ctx == null || _rules == null) return;
        int level = _rules.Low(percent);
        if (level == 0) return;
        _ctx.Log($"Power: battery low ({percent}%)");
        _ctx.Activities.Post(LowAlert(level, percent));
    }

    static string BatteryGlyph(int percent) => percent <= 15 ? "\uE850" : percent <= 40 ? "\uE851" : "\uEBAA";

    static IslandAlert LowAlert(int level, int percent) => level <= 10
        ? ComputerAlerts.Wide("power-low", "\uE850", "Battery very low", $"{percent}%", Theme.Red, 50)
        : ComputerAlerts.Wide("power-low", "\uE851", "Battery low", $"{percent}%", Theme.Orange);

    public override IEnumerable<DemoScene> GetDemoScenes()
    {
        yield return new DemoScene { Name = "power-charging-mark", State = IslandState.Idle, Marks = new Dictionary<string, IslandMark> { ["charging"] = Bolt } };
        yield return new DemoScene { Name = "power-low20", State = IslandState.AlertWide, Alert = LowAlert(20, 20) };
        yield return new DemoScene { Name = "power-low10", State = IslandState.AlertWide, Alert = LowAlert(10, 9) };
    }
}
