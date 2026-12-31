using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using ShourZnotch.Core;

namespace ShourZnotch.Features.Computer;

public sealed class KeysSettings
{
    public const string Section = "keys";
    public bool CapsLock { get; set; } = true;
    public bool Language { get; set; }
}

/// Caps Lock and input language, by looking three times a second. No keyboard hook.
public sealed class KeysFeature : IslandFeature
{
    FeatureContext? _ctx;
    KeysSettings _settings = new();
    System.Threading.Timer? _timer;
    bool _shown;
    // test seam: the state of the key
    internal Func<bool> Caps = CapsOn;
    nint _layout;
    int _busy;

    public override string Id => "keys";
    public override string Name => "Caps Lock and language";
    public override string Description => "A C beside the time while Caps Lock is on, and a note when the typing language changes.";
    public override int Order => 240;

    public override void Start(FeatureContext context)
    {
        _ctx = context;
        _settings = context.Settings.Get<KeysSettings>(KeysSettings.Section);
        _shown = false;       // the first look shows the C if Caps Lock is on already
        _layout = Layout();
        _timer = new System.Threading.Timer(_ => { if (!ShourZnotch.Core.Decor.Locked) Poll(); }, null, 300, 300);
    }

    public override void Stop()
    {
        _timer?.Dispose();
        _timer = null;
        _ctx?.Island.SetMark("caps-lock", null);
        _ctx = null;
    }

    internal void Poll()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            var context = _ctx;
            if (context == null) return;
            bool caps = _settings.CapsLock && Caps();
            if (caps != _shown)
            {
                _shown = caps;
                context.Ui(() => { if (ReferenceEquals(context, _ctx)) context.Island.SetMark("caps-lock", caps ? CapsMark : null); });
            }
            var layout = Layout();
            // 0 = unknown (some console windows): keep what we knew
            if (layout != 0 && layout != _layout)
            {
                bool known = _layout != 0;
                _layout = layout;
                if (known && _settings.Language) context.Ui(() => context.Island.ShowBeside(LanguageNote(LanguageName(layout))));
            }
        }
        catch (Exception ex) { _ctx?.Log($"Caps Lock: {ex.Message}"); }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }

    static bool CapsOn() => (GetKeyState(0x14 /* VK_CAPITAL */) & 1) != 0;

    static nint Layout()
    {
        var window = GetForegroundWindow();
        return window == 0 ? 0 : GetKeyboardLayout(GetWindowThreadProcessId(window, 0));
    }

    static string LanguageName(nint layout)
    {
        int language = (int)(layout & 0xFFFF);
        try { return CultureInfo.GetCultureInfo(language).EnglishName; }
        catch (CultureNotFoundException) { return $"0x{language:X4}"; }
    }

    static readonly IslandMark CapsMark = new("C", Colors.White, Rank: 4);

    static SideNote LanguageNote(string name) => new("\uE775", name);

    public override FrameworkElement CreateSettingsView(FeatureContext context)
    {
        var s = context.Settings.Get<KeysSettings>(KeysSettings.Section);
        void Save() => context.Settings.Save(KeysSettings.Section);
        return SettingsUi.Section("Show",
            SettingsUi.Toggle("A C beside the time while Caps Lock is on", s.CapsLock, v => { s.CapsLock = v; Save(); }),
            SettingsUi.Toggle("Typing language changes", s.Language, v => { s.Language = v; Save(); }));
    }

    public override IEnumerable<DemoScene> GetDemoScenes()
    {
        yield return new DemoScene { Name = "keys-caps-mark", State = IslandState.Idle, Marks = new Dictionary<string, IslandMark> { ["caps-lock"] = CapsMark } };
        yield return new DemoScene { Name = "keys-language", State = IslandState.Idle, Beside = LanguageNote("English (United States)") };
    }

    [DllImport("user32.dll")] static extern short GetKeyState(int key);
    [DllImport("user32.dll")] static extern nint GetKeyboardLayout(uint thread);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, nint processId);
}
