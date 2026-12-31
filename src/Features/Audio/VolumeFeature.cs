using System.Windows;
using System.Windows.Controls;
using ShourZnotch.Core;

namespace ShourZnotch.Features.Audio;

public sealed class VolumeSettings
{
    public const string Section = "volume";
    /// Take the volume keys, so that Windows' own pop-up does not appear.
    public bool TakeKeys { get; set; } = true;
    /// Turn loud sound down when headphones are plugged in or connect.
    public bool SoftHeadphones { get; set; } = true;
}

/// The capsule beside the island for volume, mute and a change of output device.
public sealed class VolumeFeature : IslandFeature
{
    FeatureContext? _context;
    AudioService? _audio;
    VolumeKeys? _keys;
    VolumeSettings _settings = new();
    double _level;
    bool _muted;

    public override string Id => "volume";
    public override bool EnabledByDefault => false;      // takes over keys or a Windows pop-up: opt in under Settings
    public override string Name => "Volume and sound output";
    public override string Description => "A small slider beside the island when the volume changes, and the sound device when it switches.";
    public override int Order => 20;

    public override void Start(FeatureContext context)
    {
        _context = context;
        ShourZnotch.Features.NowPlaying.Calm.Follow(context.Settings);
        _audio = AudioService.Acquire(context);
        if (_audio == null) throw new InvalidOperationException("Windows sound is not available.");
        _level = _audio.Volume;      // the value found at start is never announced
        _muted = _audio.Muted;
        _audio.VolumeNotified += OnVolume;
        _audio.DefaultOutputChanged += OnOutput;

        _settings = context.Settings.Get<VolumeSettings>(VolumeSettings.Section);
        var keys = _keys = new VolumeKeys((level, muted, push) => context.Ui(() => AfterKey(context, level, muted, push)), context.Log)
        {
            On = _settings.TakeKeys,
        };
        context.Island.StateChanged += OnState;
        context.Settings.Changed += OnSettings;
        // later: at startup ShourZnotch looks for a full-screen program only after the features have started
        context.Ui(() =>
        {
            if (_keys != keys) return;          // stopped again already
            keys.State = context.Island.State;
            keys.Start();
        });
    }

    public override void Stop()
    {
        if (_keys != null && _context != null)
        {
            _context.Island.StateChanged -= OnState;
            _context.Settings.Changed -= OnSettings;
            _keys.Dispose();
            _keys = null;
        }
        if (_audio != null && _context != null)
        {
            _audio.VolumeNotified -= OnVolume;
            _audio.DefaultOutputChanged -= OnOutput;
            _context.Island.ShowBeside(null);
            AudioService.Release(_context);
        }
        _audio = null; _context = null;
    }

    void OnState(object? sender, EventArgs e)
    {
        if (_keys != null && _context != null) _keys.State = _context.Island.State;
    }

    void OnSettings(string section)
    {
        if (section == VolumeSettings.Section && _keys != null) _keys.On = _settings.TakeKeys;
    }

    /// Shown here even when nothing changed (already at 0% or 100%), as the key was still pressed.
    void AfterKey(FeatureContext context, double level, bool muted, int push)
    {
        if (_context != context) return;        // arrived after Stop
        _level = level; _muted = muted;         // so that Windows' own report of it is not news
        Show(context, level, muted, push);
    }

    void OnVolume(bool own, double level, bool muted)
    {
        // our own sliders already show the value, and a volume key is shown by AfterKey
        int? push = Announce(own || _keys?.Quiet == true, _level, level, _muted, muted);
        _level = level; _muted = muted;
        if (push is { } p && _context != null) Show(_context, level, muted, p);
    }

    /// For a change Windows reports: null = nothing to show, otherwise which way the level was pushed.
    internal static int? Announce(bool ours, double was, double level, bool wasMuted, bool muted)
    {
        bool moved = Math.Abs(level - was) > 0.004;
        if (ours || (!moved && muted == wasMuted)) return null;
        return moved ? Math.Sign(level - was) : 0;
    }

    internal void Show(FeatureContext context, double level, bool muted, int push = 0) =>
        context.Island.ShowBeside(new SideNote(AudioGlyphs.ForLevel(level, muted), Level: level, Muted: muted, Push: push));

    static SideNote OutputNote(string name) => new(AudioGlyphs.ForDevice(name), name.Split(" (")[0]);

    /// The most headphones start at.
    internal const double HeadphoneStart = 0.35;

    internal static bool IsHeadphones(string name) =>
        new[] { "headphone", "headset", "earphone", "earbud", "buds", "airpods" }.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase));

    void OnOutput(string name)
    {
        if (_audio == null || _context == null) return;
        if (_settings.SoftHeadphones && IsHeadphones(name) && _audio.Volume > HeadphoneStart)
            _audio.Volume = HeadphoneStart;      // before they are on anyone's ears at full
        _level = _audio.Volume;      // another device has its own volume: not a change to announce
        _muted = _audio.Muted;
        _context.Island.ShowBeside(OutputNote(name));
    }

    public override FrameworkElement CreateSettingsView(FeatureContext context)
    {
        var s = context.Settings.Get<VolumeSettings>(VolumeSettings.Section);
        var page = new StackPanel();
        page.Children.Add(SettingsUi.Toggle("Start headphones quietly", s.SoftHeadphones, v => { s.SoftHeadphones = v; context.Settings.Save(VolumeSettings.Section); },
            "When headphones connect with the sound above 35%, it is turned down to 35%."));
        page.Children.Add(SettingsUi.Toggle("Hide Windows' own volume pop-up", s.TakeKeys, v => { s.TakeKeys = v; context.Settings.Save(VolumeSettings.Section); },
            // the screenshot card and other alerts are cards too, but ShourZnotch keeps the keys for those
            "Windows still shows it while an administrator program is in front, while the island is hidden for a full-screen "
          + "program, or while you have opened a card or the panel."));
        return page;
    }

    public override IEnumerable<DemoScene> GetDemoScenes()
    {
        SideNote Volume(double level, bool muted = false) => new(AudioGlyphs.ForLevel(level, muted), Level: level, Muted: muted);
        foreach (var (name, level) in new[] { ("volume-0", 0.0), ("volume-5", 0.05), ("volume-62", 0.62), ("volume-full", 1.0) })
            yield return new DemoScene { Name = name, State = IslandState.Idle, Beside = Volume(level) };
        yield return new DemoScene { Name = "volume-muted", State = IslandState.Idle, Beside = Volume(0.62, true) };
        yield return new DemoScene { Name = "volume-busy", State = IslandState.Compact, Attached = new SampleMusic(), Right = new SampleMusic(), Beside = Volume(0.62) };
        yield return new DemoScene { Name = "volume-output", State = IslandState.Idle, Beside = OutputNote("Headphones (Sample Wireless Audio)") };
    }
}
