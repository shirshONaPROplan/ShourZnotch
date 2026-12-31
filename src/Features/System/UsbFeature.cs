using Microsoft.Win32;
using ShourZnotch.Core;
using Windows.Devices.Enumeration;

namespace ShourZnotch.Features.Computer;

/// When an arrival is worth saying. No OS calls; the time is passed in.
sealed class UsbArrivals
{
    static readonly TimeSpan Quiet = TimeSpan.FromSeconds(10);
    DateTime _quietUntil, _lastAt;
    string _last = "";
    readonly Dictionary<string, DateTime> _left = new();
    static readonly TimeSpan Blink = TimeSpan.FromSeconds(60);

    public void Gone(string id, DateTime now) { lock (_left) _left[id] = now; }

    /// Back within a minute: the computer reset it (a radio, a mouse receiver); nobody plugged it in.
    public bool Returned(string id, DateTime now) { lock (_left) return _left.TryGetValue(id, out var at) && now - at < Blink; }

    /// After sleep everything is found again.
    public void Resumed(DateTime now) => _quietUntil = now + Quiet;

    /// `initial`: found by the first listing, so it was plugged in already.
    public bool News(string name, bool initial, DateTime now)
    {
        if (initial || now < _quietUntil) return false;
        bool again = name == _last && now - _lastAt < Quiet;      // a phone reconnects when its USB mode changes
        _last = name; _lastAt = now;
        return !again;
    }
}

/// Names what was just plugged into USB, beside the island.
public sealed class UsbFeature : IslandFeature
{
    const string Glyph = "\uE88E";

    FeatureContext? _ctx;
    UsbArrivals _arrivals = new();
    DeviceWatcher? _watcher;
    PowerModeChangedEventHandler? _power;

    public override string Id => "usb";
    public override string Name => "USB devices";
    public override string Description => "Names a USB device beside the island when you plug it in.";
    public override int Order => 245;

    public override void Start(FeatureContext context)
    {
        _ctx = context;
        var arrivals = _arrivals = new UsbArrivals();
        _power = (_, e) => { if (e.Mode == PowerModes.Resume) context.Ui(() => arrivals.Resumed(DateTime.Now)); };
        SystemEvents.PowerModeChanged += _power;
        try
        {
            var watcher = DeviceInformation.CreateWatcher(UsbNames.Selector, new[] { UsbNames.InstanceId }, DeviceInformationKind.DeviceInterface);
            bool listed = false;
            watcher.Added += (sender, device) =>
            {
                if (listed && !arrivals.Returned(device.Id, DateTime.Now) && device.Properties.TryGetValue(UsbNames.InstanceId, out var id) && id is string instance)
                    _ = Announce(context, instance);
            };
            // must be subscribed, or the watcher stops reporting properly
            watcher.Updated += (_, _) => { };
            watcher.Removed += (_, gone) => arrivals.Gone(gone.Id, DateTime.Now);
            watcher.EnumerationCompleted += (_, _) => listed = true;
            watcher.Start();
            _watcher = watcher;
        }
        catch (Exception ex) { context.Log($"USB: {ex.GetType().Name}"); }
    }

    public override void Stop()
    {
        if (_power != null) SystemEvents.PowerModeChanged -= _power;
        _power = null;
        try
        {
            if (_watcher?.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted) _watcher.Stop();
        }
        catch (Exception ex) { _ctx?.Log($"USB: {ex.GetType().Name}"); }
        _watcher = null;
        _ctx = null;
    }

    async Task Announce(FeatureContext context, string instance)
    {
        try
        {
            var name = await UsbNames.Read(instance);
            context.Ui(() => { if (ReferenceEquals(context, _ctx)) Say(context, name, false, DateTime.Now); });
        }
        catch (Exception ex) { context.Log($"USB: {ex.GetType().Name}"); }      // no names or serial numbers in the log
    }

    internal void Say(FeatureContext context, string name, bool initial, DateTime now)
    {
        if (!_arrivals.News(name, initial, now)) return;
        context.Log("USB: connected");
        context.Island.ShowBeside(new SideNote(Glyph, name));
    }

    internal void Resumed(DateTime now) => _arrivals.Resumed(now);

    public override IEnumerable<DemoScene> GetDemoScenes()
    {
        yield return new DemoScene { Name = "usb-note", State = IslandState.Idle, Beside = new SideNote(Glyph, "SanDisk Ultra") };
        yield return new DemoScene
        {
            Name = "usb-note-busy", State = IslandState.Compact, Attached = new SampleMusic(), Right = new SampleMusic(),
            Beside = new SideNote(Glyph, "SanDisk Ultra Fit USB 3.2 Gen1"),
        };
    }
}
