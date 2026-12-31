using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ShourZnotch.Core;
using ShourZnotch.Features.Studio;

namespace ShourZnotch.Features.Computer;

public sealed class BrightnessSettings
{
    /// Show only ShourZnotch's bar, not Windows' pop-up as well.
    public bool HideWindowsPopUp { get; set; } = true;
}

/// Reports the built-in screen's brightness.
public sealed class BrightnessFeature : IslandFeature, IBrightnessControl
{
    FeatureContext? _ctx;
    PowerSettingListener? _listener;
    DispatcherTimer? _write;
    int _percent = -1;
    int? _wanted;
    long _setAt = long.MinValue / 2;     // when we last asked for a value ourselves
    bool _available, _baseline, _plugged;

    public override string Id => "brightness";
    public override bool EnabledByDefault => false;      // takes over keys or a Windows pop-up: opt in under Settings
    public override string Name => "Brightness";
    public override string Description => "Shows the screen brightness when it changes.";
    public override int Order => 250;

    FlyoutHider? _hider;
    Action<string>? _onSettings;

    void Hide()
    {
        bool wanted = _ctx != null && _available && _ctx.Settings.Get<BrightnessSettings>("brightness").HideWindowsPopUp;
        if (wanted && _hider == null)
        {
            var island = _ctx!.Island;
            _hider = new FlyoutHider(() => island.State != IslandState.Hidden, _ctx.Log);
        }
        else if (!wanted) { _hider?.Dispose(); _hider = null; }
    }

    public override FrameworkElement CreateSettingsView(FeatureContext context)
    {
        var s = context.Settings.Get<BrightnessSettings>("brightness");
        return SettingsUi.Toggle("Hide Windows' own brightness pop-up", s.HideWindowsPopUp,
            v => { s.HideWindowsPopUp = v; context.Settings.Save("brightness"); }, "Only ShourZnotch's bar shows.");
    }

    public bool IsAvailable => _available;
    public event EventHandler? Changed;

    public double Brightness
    {
        get => Math.Max(0, _percent) / 100.0;
        set
        {
            if (!_available || _write == null || !double.IsFinite(value)) return;
            _wanted = (int)Math.Round(Math.Clamp(value, 0, 1) * 100);
            _percent = _wanted.Value;
            _setAt = Environment.TickCount64;
            if (!_write.IsEnabled) { Write(); _write.Start(); }    // at once, then at most 10 times a second
        }
    }

    public override void Start(FeatureContext context)
    {
        _ctx = context;
        _baseline = false;
        _wanted = null;
        _plugged = PowerStatus.Read() is { Plugged: true };
        _percent = Read(_plugged) ?? -1;
        _write = new DispatcherTimer(DispatcherPriority.Normal, context.Dispatcher) { Interval = TimeSpan.FromMilliseconds(100) };
        _write.Tick += (_, _) => { if (_wanted == null) _write?.Stop(); else Write(); };
        _listener = new PowerSettingListener(context.Island, StudioInterop.VideoBrightness, p => context.Ui(() => OnValue(p)));
        _available = _listener.Registered && _percent >= 0;
        context.Services.Add<IBrightnessControl>(this);
        _onSettings = section => { if (section == "brightness") Hide(); };
        context.Settings.Changed += _onSettings;
        if (context.Instance == "main") Hide();            // a test run leaves Windows as it is
    }

    public override void Stop()
    {
        _listener?.Dispose(); _listener = null;
        _hider?.Dispose(); _hider = null;
        if (_ctx != null && _onSettings != null) _ctx.Settings.Changed -= _onSettings;
        _write?.Stop(); _write = null;
        _ctx?.Services.Remove<IBrightnessControl>(this);
        _available = false;
        _ctx = null;
    }

    static int? Read(bool plugged)
    {
        try
        {
            if (StudioInterop.PowerGetActiveScheme(0, out var scheme) != 0) return null;
            try
            {
                var sub = StudioInterop.SubVideo;
                var setting = StudioInterop.VideoBrightness;
                int result = plugged
                    ? StudioInterop.PowerReadACValueIndex(0, scheme, ref sub, ref setting, out int value)
                    : StudioInterop.PowerReadDCValueIndex(0, scheme, ref sub, ref setting, out value);
                return result == 0 && value is >= 0 and <= 100 ? value : null;
            }
            finally { StudioInterop.LocalFree(scheme); }
        }
        catch (Exception) { return null; }
    }

    /// Writes the last wanted value into the active power plan and applies it.
    void Write()
    {
        if (_wanted is not { } percent) return;
        _wanted = null;
        bool ok = false;
        try
        {
            if (StudioInterop.PowerGetActiveScheme(0, out var scheme) == 0)
            {
                try
                {
                    var sub = StudioInterop.SubVideo;
                    var setting = StudioInterop.VideoBrightness;
                    int result = PowerStatus.Read() is { Plugged: true }
                        ? StudioInterop.PowerWriteACValueIndex(0, scheme, ref sub, ref setting, percent)
                        : StudioInterop.PowerWriteDCValueIndex(0, scheme, ref sub, ref setting, percent);
                    ok = result == 0 && StudioInterop.PowerSetActiveScheme(0, scheme) == 0;
                }
                finally { StudioInterop.LocalFree(scheme); }
            }
        }
        catch (Exception ex) { _ctx?.Log($"Brightness: {ex.Message}"); }
        if (ok) return;
        _ctx?.Log("Brightness: Windows did not accept the new value");
        _available = false;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    void OnValue(int percent)
    {
        if (_ctx == null || percent is < 0 or > 100) return;
        // while a slider is being dragged, the report of an earlier step must not pull it back
        if (percent != _percent && Environment.TickCount64 - _setAt < 500) return;
        bool plugged = PowerStatus.Read() is { Plugged: true };
        // the first message is only the current value; a jump caused by the charger is not worth a second alert
        bool announce = _baseline && plugged == _plugged && percent != _percent;
        bool changed = percent != _percent;
        _baseline = true;
        _plugged = plugged;
        _percent = percent;
        _available = true;
        if (changed) Changed?.Invoke(this, EventArgs.Empty);
        if (!announce) return;
        _hider?.Sweep();          // in case its window was made since the last look
        _ctx.Island.ShowBeside(Note(percent));
    }

    static SideNote Note(int percent) => new("\uE706", Level: percent / 100.0);

    public override IEnumerable<DemoScene> GetDemoScenes()
    {
        yield return new DemoScene { Name = "brightness-note", State = IslandState.Idle, Beside = Note(70) };
    }
}
