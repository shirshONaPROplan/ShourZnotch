using System.Runtime.InteropServices;
using ShourZnotch.Core;

namespace ShourZnotch.Features.Audio;

/// Default output device: volume, mute, peak meter and the list of outputs. One shared instance,
/// counted by its users (music and volume features), so switching one of them off never breaks the other.
/// Everything here runs on the UI thread; Windows calls the callback objects on its own threads and they only post.
sealed class AudioService : IAudioControl, IDisposable
{
    const int ClsCtxAll = 23;

    static AudioService? _instance;
    static int _users;

    /// Null when Windows audio cannot be reached; callers carry on without it.
    public static AudioService? Acquire(FeatureContext context)
    {
        if (_instance == null)
        {
            try { _instance = new AudioService(context); }
            catch (Exception ex) { context.Log($"audio: not available: {ex.Message}"); return null; }
            context.Services.Add<IAudioControl>(_instance);
        }
        _users++;
        return _instance;
    }

    public static void Release(FeatureContext context)
    {
        if (_instance == null || --_users > 0) return;
        context.Services.Remove<IAudioControl>(_instance);
        _instance.Dispose();
        _instance = null;
        _users = 0;
    }

    readonly FeatureContext _context;
    Guid _own = Guid.NewGuid();
    readonly IMMDeviceEnumerator _enumerator;
    readonly VolumeCallback _volumeCallback;
    readonly DeviceCallback _deviceCallback;
    IMMDevice? _device;
    IAudioEndpointVolume? _volume;
    IAudioMeterInformation? _meter;
    string _deviceId = "";
    int _devicePosted;
    bool _disposed;

    AudioService(FeatureContext context)
    {
        _context = context;
        _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCo();
        _volumeCallback = new VolumeCallback(this);
        _deviceCallback = new DeviceCallback(this);
        Attach();
        _enumerator.RegisterEndpointNotificationCallback(_deviceCallback);
    }

    public event EventHandler? Changed;
    /// A notification from Windows: (caused by us, volume 0..1, muted).
    public event Action<bool, double, bool>? VolumeNotified;
    /// The default output is now another device (its friendly name).
    public event Action<string>? DefaultOutputChanged;

    public bool HasDevice => _volume != null;

    public double Volume
    {
        get => _volume != null && _volume.GetMasterVolumeLevelScalar(out var v) == 0 ? v : 0;
        set => _volume?.SetMasterVolumeLevelScalar((float)Math.Clamp(value, 0, 1), ref _own);
    }

    public bool Muted
    {
        get => _volume != null && _volume.GetMute(out var m) == 0 && m;
        set => _volume?.SetMute(value, ref _own);
    }

    /// Loudness of everything playing on the default device right now, 0..1. Negative if it cannot be read.
    public float Peak => _meter != null && _meter.GetPeakValue(out var p) == 0 ? p : -1;

    public IReadOnlyList<AudioOutput> GetOutputs()
    {
        var list = new List<AudioOutput>();
        try
        {
            if (_enumerator.EnumAudioEndpoints(EDataFlow.Render, 1, out var devices) != 0) return list;
            devices.GetCount(out int count);
            for (int i = 0; i < count; i++)
            {
                if (devices.Item(i, out var device) != 0) continue;
                if (device.GetId(out var id) == 0) list.Add(new AudioOutput(id, NameOf(device), id == _deviceId));
                Marshal.ReleaseComObject(device);
            }
            Marshal.ReleaseComObject(devices);
        }
        catch (Exception ex) { _context.Log($"audio: listing outputs failed: {ex.Message}"); }
        return list;
    }

    public bool SetDefaultOutput(string id)
    {
        try
        {
            var policy = (IPolicyConfig)new PolicyConfigCo();
            try
            {
                bool ok = true;
                foreach (var role in new[] { ERole.Console, ERole.Multimedia, ERole.Communications })
                    ok &= policy.SetDefaultEndpoint(id, role) == 0;
                return ok;
            }
            finally { Marshal.ReleaseComObject(policy); }
        }
        catch (Exception ex) { _context.Log($"audio: could not switch output: {ex.Message}"); return false; }
    }

    static string NameOf(IMMDevice device)
    {
        if (device.OpenPropertyStore(0, out var store) != 0) return "Sound output";
        var key = PropertyKey.FriendlyName;
        string? name = store.GetValue(ref key, out var value) == 0 ? value.TakeString() : null;
        Marshal.ReleaseComObject(store);
        return string.IsNullOrEmpty(name) ? "Sound output" : name;
    }

    void Attach()
    {
        if (_enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Multimedia, out var device) != 0) return;
        _device = device;
        device.GetId(out _deviceId);

        var iid = typeof(IAudioEndpointVolume).GUID;
        if (device.Activate(ref iid, ClsCtxAll, 0, out var volume) == 0)
        {
            _volume = (IAudioEndpointVolume)volume;
            _volume.RegisterControlChangeNotify(_volumeCallback);
        }
        iid = typeof(IAudioMeterInformation).GUID;
        if (device.Activate(ref iid, ClsCtxAll, 0, out var meter) == 0) _meter = (IAudioMeterInformation)meter;
    }

    void Detach()
    {
        try
        {
            _volume?.UnregisterControlChangeNotify(_volumeCallback);
            if (_volume != null) Marshal.ReleaseComObject(_volume);
            if (_meter != null) Marshal.ReleaseComObject(_meter);
            if (_device != null) Marshal.ReleaseComObject(_device);
        }
        catch (Exception ex) { _context.Log($"audio: releasing device: {ex.Message}"); }
        _volume = null; _meter = null; _device = null; _deviceId = "";
    }

    /// Windows reports one change several times (once per role), so they are gathered into one.
    void PostDeviceCheck()
    {
        if (Interlocked.Exchange(ref _devicePosted, 1) == 1) return;
        _context.Ui(() =>
        {
            Interlocked.Exchange(ref _devicePosted, 0);
            if (!_disposed) CheckDevice();
        });
    }

    void CheckDevice()
    {
        string id = "";
        IMMDevice? device = null;
        if (_enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Multimedia, out var found) == 0)
        {
            device = found;
            device.GetId(out id);
        }
        bool changed = id != _deviceId;
        string name = changed && device != null ? NameOf(device) : "";
        // never release the wrapper we are still using
        if (device != null && !ReferenceEquals(device, _device)) Marshal.ReleaseComObject(device);
        if (changed)
        {
            Detach();
            Attach();
            if (name.Length > 0) DefaultOutputChanged?.Invoke(name);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _enumerator.UnregisterEndpointNotificationCallback(_deviceCallback); }
        catch (Exception ex) { _context.Log($"audio: {ex.Message}"); }
        Detach();
        Marshal.ReleaseComObject(_enumerator);
    }

    sealed class VolumeCallback(AudioService owner) : IAudioEndpointVolumeCallback
    {
        public int OnNotify(nint data)
        {
            var n = Marshal.PtrToStructure<AudioVolumeNotification>(data);
            owner._context.Ui(() =>
            {
                if (owner._disposed) return;
                owner.VolumeNotified?.Invoke(n.Context == owner._own, n.Volume, n.Muted != 0);
                owner.Changed?.Invoke(owner, EventArgs.Empty);
            });
            return 0;
        }
    }

    sealed class DeviceCallback(AudioService owner) : IMMNotificationClient
    {
        public void OnDeviceStateChanged(string id, int state) => owner.PostDeviceCheck();
        public void OnDeviceAdded(string id) => owner.PostDeviceCheck();
        public void OnDeviceRemoved(string id) => owner.PostDeviceCheck();
        public void OnDefaultDeviceChanged(EDataFlow flow, ERole role, string? id) { if (flow == EDataFlow.Render) owner.PostDeviceCheck(); }
        public void OnPropertyValueChanged(string id, PropertyKey key) { }
    }
}
