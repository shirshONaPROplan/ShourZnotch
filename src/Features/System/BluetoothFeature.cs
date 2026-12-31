using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using ShourZnotch.Core;
using ShourZnotch.Features.Studio;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace ShourZnotch.Features.Computer;

public sealed record BluetoothInfo(string Name, int? Battery);

/// Lets the System page list what is connected.
public interface IBluetoothDevices
{
    IReadOnlyList<BluetoothInfo> Connected { get; }
}

/// The connected devices of the classic and the low-energy watcher, merged by name. UI thread only.
sealed class BluetoothList
{
    static readonly TimeSpan SameDevice = TimeSpan.FromSeconds(3);

    sealed record Device(string Name, Guid Container);

    readonly Dictionary<string, Device> _devices = new();
    readonly Dictionary<string, DateTime> _announced = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, int> _battery = new(StringComparer.OrdinalIgnoreCase);

    /// Returns true if this is news: connected after the first listing, and not already known under the same name.
    public bool Add(string id, string name, Guid container, bool initial, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        bool known = _devices.Values.Any(d => d.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        _devices[id] = new Device(name, container);
        if (initial || known || (_announced.TryGetValue(name, out var at) && now - at < SameDevice)) return false;
        _announced[name] = now;
        _battery.Remove(name);
        return true;
    }

    public void Rename(string id, string? name, Guid? container)
    {
        if (!_devices.TryGetValue(id, out var d)) return;
        _devices[id] = new Device(string.IsNullOrWhiteSpace(name) ? d.Name : name, container ?? d.Container);
    }

    public void Remove(string id) => _devices.Remove(id);

    public IReadOnlyList<Guid> Containers(string name) => _devices.Values
        .Where(d => d.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && d.Container != Guid.Empty)
        .Select(d => d.Container).Distinct().ToList();

    public void SetBattery(string name, int percent) => _battery[name] = percent;

    public IReadOnlyList<BluetoothInfo> Connected => _devices.Values.Select(d => d.Name)
        .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)
        .Select(n => new BluetoothInfo(n, _battery.TryGetValue(n, out var b) ? b : null)).ToList();
}

public sealed class BluetoothFeature : IslandFeature, IBluetoothDevices
{
    const string ContainerProperty = "System.Devices.Aep.ContainerId";
    const string BatteryProperty = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";

    FeatureContext? _ctx;
    BluetoothList _list = new();
    readonly List<DeviceWatcher> _watchers = new();
    volatile IReadOnlyList<BluetoothInfo> _connected = Array.Empty<BluetoothInfo>();

    public override string Id => "bluetooth";
    public override string Name => "Bluetooth devices";
    public override string Description => "Shows when headphones or another Bluetooth device connects, with its battery if Windows knows it.";
    public override int Order => 210;

    /// Safe to read from any thread.
    public IReadOnlyList<BluetoothInfo> Connected => _connected;

    public override void Start(FeatureContext context)
    {
        _ctx = context;
        _list = new BluetoothList();
        context.Services.Add<IBluetoothDevices>(this);
        Watch(context, BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected));
        Watch(context, BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected));
    }

    public override void Stop()
    {
        foreach (var watcher in _watchers)
        {
            try
            {
                if (watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted) watcher.Stop();
            }
            catch (Exception ex) { _ctx?.Log($"Bluetooth: {ex.Message}"); }
        }
        _watchers.Clear();
        _ctx?.Services.Remove<IBluetoothDevices>(this);
        _connected = Array.Empty<BluetoothInfo>();
        _ctx = null;
    }

    void Watch(FeatureContext context, string selector)
    {
        try
        {
            var watcher = DeviceInformation.CreateWatcher(selector, new[] { ContainerProperty });
            bool listed = false;     // everything before the first listing was connected already
            var list = _list;
            void Ui(Action action) => context.Ui(() =>
            {
                if (!ReferenceEquals(context, _ctx) || !ReferenceEquals(list, _list)) return;
                action();
                _connected = list.Connected;
            });
            watcher.Added += (sender, device) =>
            {
                bool initial = !listed;
                var (id, name, container) = (device.Id, device.Name, Container(device.Properties) ?? Guid.Empty);
                Ui(() =>
                {
                    bool news = list.Add(id, name, container, initial, DateTime.UtcNow);
                    _connected = list.Connected;
                    if (news) _ = Announce(context, list, name);
                    else if (initial) _ = ReadBattery(context, list, name);
                });
            };
            // must be subscribed, or the watcher stops reporting properly
            watcher.Updated += (_, update) =>
            {
                var (id, container) = (update.Id, Container(update.Properties));
                var name = update.Properties.TryGetValue("System.ItemNameDisplay", out var n) ? n as string : null;
                Ui(() => list.Rename(id, name, container));
            };
            watcher.Removed += (_, update) => { var id = update.Id; Ui(() => list.Remove(id)); };
            watcher.EnumerationCompleted += (_, _) => listed = true;
            watcher.Start();
            _watchers.Add(watcher);
        }
        catch (Exception ex) { context.Log($"Bluetooth: {ex.Message}"); }
    }

    static Guid? Container(IReadOnlyDictionary<string, object> properties) =>
        properties.TryGetValue(ContainerProperty, out var v) && v is Guid g ? g : null;

    /// The name shows beside the island at once; the battery joins it if Windows has a figure now, or 2 or 6 s later.
    async Task Announce(FeatureContext context, BluetoothList list, string name)
    {
        var shown = name.Length > 11 ? name.Split(' ')[0] : name;
        context.Log($"Bluetooth: {name} connected");
        context.Island.ShowBeside(new SideNote(Glyph(name), shown));
        await ReadBattery(context, list, name, percent => context.Island.ShowBeside(new SideNote(Glyph(name), $"{shown} {percent}%")));
    }

    async Task ReadBattery(FeatureContext context, BluetoothList list, string name, Action<int>? found = null)
    {
        try
        {
            foreach (var wait in new[] { 0, 2000, 4000 })
            {
                if (wait > 0) await Task.Delay(wait);
                if (!ReferenceEquals(context, _ctx) || !ReferenceEquals(list, _list)) return;
                var containers = list.Containers(name);
                if (containers.Count == 0) continue;
                if (await QueryBattery(containers) is not { } percent) continue;
                list.SetBattery(name, percent);
                _connected = list.Connected;
                found?.Invoke(percent);
                return;
            }
        }
        catch (Exception ex) { context.Log($"Bluetooth battery: {ex.Message}"); }
    }

    /// Windows keeps the battery level on the device's hardware entry, found through the shared container id.
    internal static async Task<int?> QueryBattery(IReadOnlyList<Guid> containers)
    {
        var devices = await DeviceInformation.FindAllAsync(
            "System.Devices.DeviceInstanceId:~<\"BTH\"",
            new[] { BatteryProperty, "System.Devices.ContainerId" },
            DeviceInformationKind.Device);
        foreach (var d in devices)
        {
            if (!d.Properties.TryGetValue("System.Devices.ContainerId", out var c) || c is not Guid id || !containers.Contains(id)) continue;
            if (d.Properties.TryGetValue(BatteryProperty, out var v) && v is byte percent && percent <= 100) return percent;
        }
        return null;
    }

    static string Glyph(string name)
    {
        var lower = name.ToLowerInvariant();
        return lower.Contains("head") || lower.Contains("ear") || lower.Contains("buds") || lower.Contains("airpods") ? "\uE7F6" : "\uE702";
    }

    public override IEnumerable<DemoScene> GetDemoScenes()
    {
        yield return new DemoScene { Name = "bluetooth-note", State = IslandState.Idle, Beside = new SideNote("\uE7F6", "Buds 80%") };
    }
}
