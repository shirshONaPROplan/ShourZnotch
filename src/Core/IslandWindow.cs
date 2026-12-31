using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace ShourZnotch.Core;

/// The one layered window: never resized to animate, never activated (except while typing is wanted),
/// not in Alt+Tab or the taskbar, and click-through wherever nothing is drawn.
sealed class IslandWindow : Window, IIslandHost
{
    const int HotkeyId = 1;

    readonly Func<double, bool> _tick;
    readonly List<Action<int, nint, nint>> _hooks = new();
    IslandController? _controller;
    nint _previous;
    double _scale = 1;
    bool _keyboard, _hotkey, _quitting;

    public IslandWindow()
    {
        Title = "ShourZnotch";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = null;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Manual;
        UseLayoutRounding = false;
        Width = Metrics.WindowWidth; Height = Metrics.WindowHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = (SystemParameters.PrimaryScreenWidth - Metrics.WindowWidth) / 2;
        Top = 0;

        Surface = new IslandSurface { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        Content = Surface;
        _tick = dt => Surface.Step(dt);
        Surface.FramesNeeded += () => FrameClock.Run(_tick);
    }

    public IslandSurface Surface { get; }
    /// The screen the island is on; 0 = the primary one.
    public nint Monitor { get; private set; }
    public nint Hwnd { get; private set; }
    public bool HasKeyboard => _keyboard;
    /// The shortcut that was actually registered.
    public string HotkeyName { get; private set; } = "Ctrl+Alt+Space";
    public event Action? HotkeyPressed;
    public event Action<int>? SidewaysWheel;
    /// A mouse button anywhere on the screen, down or up; only while WatchClicks is on.
    public event Action<bool>? MouseButton;
    bool _watchingClicks;

    public void WatchClicks(bool on)
    {
        if (on == _watchingClicks || Hwnd == 0) return;
        _watchingClicks = on;
        RawMouse.Watch(Hwnd, on);
    }

    public void Attach(IslandController controller)
    {
        _controller = controller;
        controller.RequestKeyboard = RequestKeyboard;
        controller.ReleaseKeyboard = ReleaseKeyboard;
        controller.HasKeyboard = () => _keyboard;
        controller.StateChanged += (_, _) => StateChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Hwnd = new WindowInteropHelper(this).Handle;
        long ex = Native.GetWindowLongPtr(Hwnd, Native.GWL_EXSTYLE);
        Native.SetWindowLongPtr(Hwnd, Native.GWL_EXSTYLE, (nint)(ex | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE));
        HwndSource.FromHwnd(Hwnd)!.AddHook(WindowProc);
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        Place();
    }

    nint WindowProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        switch (msg)
        {
            case Native.WM_MOUSEACTIVATE when !_keyboard:
                handled = true;
                return Native.MA_NOACTIVATE;
            case RawMouse.WM_INPUT:
                if (RawMouse.Button(lParam) is { } down) Log.Try("outside click", () => MouseButton?.Invoke(down));
                break;                                  // not handled: Windows has to tidy the message up
            case Native.WM_MOUSEHWHEEL:
                SidewaysWheel?.Invoke((short)((long)wParam >> 16));
                handled = true;
                break;
            case Native.WM_DPICHANGED or Native.WM_DISPLAYCHANGE:
                Dispatcher.BeginInvoke(Place);
                break;
            case Native.WM_HOTKEY when wParam == HotkeyId:
                HotkeyPressed?.Invoke();
                handled = true;
                break;
        }
        for (int i = _hooks.Count - 1; i >= 0; i--)
        {
            var hook = _hooks[i];
            Log.Try("message hook", () => hook(msg, wParam, lParam));
        }
        return 0;
    }

    void OnDisplayChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(Place);

    /// Scale setting: the window and everything in it grow together.
    public void SetScale(double scale)
    {
        scale = Math.Clamp(scale, 0.8, 1.3);
        if (scale == _scale) return;
        _scale = scale;
        Surface.LayoutTransform = scale == 1 ? Transform.Identity : new ScaleTransform(scale, scale);
        Place();
    }

    public void MoveTo(nint monitor)
    {
        Monitor = monitor;
        Place();
    }

    /// Top centre of the work area of its screen, in physical pixels.
    public void Place()
    {
        if (Hwnd == 0) return;
        var (_, work, dpi) = Native.Screen(Monitor);
        int w = (int)Math.Round(Metrics.WindowWidth * _scale * dpi / 96);
        int h = (int)Math.Round(Metrics.WindowHeight * _scale * dpi / 96);
        Native.SetWindowPos(Hwnd, Native.HWND_TOPMOST, work.Left + (work.Width - w) / 2, work.Top, w, h, Native.SWP_NOACTIVATE);
    }

    /// Puts the island back above other topmost windows.
    public void Raise()
    {
        if (Hwnd != 0)
            Native.SetWindowPos(Hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    public bool SetHotkey(bool on)
    {
        if (Hwnd == 0) return false;
        if (on && !_hotkey)
        {
            // Ctrl+Alt+Space first; another program may hold it, so adding Shift is the fallback.
            // (Letter combinations are avoided: Ctrl+Alt+P, for one, is Document Setup in InDesign.)
            const uint shift = 0x4;
            uint plain = Native.MOD_CONTROL | Native.MOD_ALT;
            foreach (var (modifiers, name) in new[] { (plain, "Ctrl+Alt+Space"), (plain | shift, "Ctrl+Alt+Shift+Space") })
            {
                if (!Native.RegisterHotKey(Hwnd, HotkeyId, modifiers | Native.MOD_NOREPEAT, Native.VK_SPACE)) continue;
                _hotkey = true;
                HotkeyName = name;
                break;
            }
        }
        else if (!on && _hotkey)
        {
            Native.UnregisterHotKey(Hwnd, HotkeyId);
            _hotkey = false;
        }
        return _hotkey == on;
    }

    // ---------- IIslandHost ----------

    public IslandState State => _controller?.State ?? IslandState.Idle;
    public new event EventHandler? StateChanged;
    public void Expand() => Dispatcher.VerifyThen(() => _controller?.Expand());
    public void Collapse() => Dispatcher.VerifyThen(() => _controller?.Collapse());
    public void OpenPanel(string? pageId = null) => Dispatcher.VerifyThen(() => _controller?.OpenPanel(pageId));

    bool _seeThrough;
    /// Faded, and every click goes to the window underneath.
    public bool SeeThrough
    {
        get => _seeThrough;
        set
        {
            if (value == _seeThrough || Hwnd == 0) return;
            _seeThrough = value;
            long ex = Native.GetWindowLongPtr(Hwnd, Native.GWL_EXSTYLE);
            Native.SetWindowLongPtr(Hwnd, Native.GWL_EXSTYLE, (nint)(value ? ex | Native.WS_EX_TRANSPARENT : ex & ~Native.WS_EX_TRANSPARENT));
            Surface.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(value ? 0.2 : 1, TimeSpan.FromMilliseconds(150)));
        }
    }

    public void RequestKeyboard()
    {
        if (Hwnd == 0) return;
        if (!_keyboard)
        {
            _previous = Native.GetForegroundWindow();
            _keyboard = true;
            long ex = Native.GetWindowLongPtr(Hwnd, Native.GWL_EXSTYLE);
            Native.SetWindowLongPtr(Hwnd, Native.GWL_EXSTYLE, (nint)(ex & ~Native.WS_EX_NOACTIVATE));
        }
        Native.SetForegroundWindow(Hwnd);
        Activate();
        Focus();
    }

    public void ReleaseKeyboard()
    {
        if (!_keyboard) return;
        _keyboard = false;
        Keyboard.ClearFocus();
        long ex = Native.GetWindowLongPtr(Hwnd, Native.GWL_EXSTYLE);
        Native.SetWindowLongPtr(Hwnd, Native.GWL_EXSTYLE, (nint)(ex | Native.WS_EX_NOACTIVATE));
        // only hand focus back if we still have it; a click elsewhere must not be undone
        if (Native.GetForegroundWindow() == Hwnd && _previous != 0 && Native.IsWindow(_previous))
            Native.SetForegroundWindow(_previous);
        _previous = 0;
    }

    public IDisposable HoldOpen() => _controller?.HoldOpen() ?? new Removal(() => { });

    public IDisposable AddMessageHook(Action<int, nint, nint> hook)
    {
        _hooks.Add(hook);
        return new Removal(() => _hooks.Remove(hook));
    }

    public void SetIndicator(string key, Color? color) => Dispatcher.VerifyThen(() => _controller?.SetIndicator(key, color));
    public void SetMark(string key, IslandMark? mark) => Dispatcher.VerifyThen(() => _controller?.SetMark(key, mark));
    public void ShowBeside(SideNote? note) => Dispatcher.VerifyThen(() => _controller?.ShowBeside(note));
    public void Open(LiveActivity activity) => Dispatcher.VerifyThen(() => _controller?.Open(activity));

    // ---------- closing ----------

    public void Quit()
    {
        _quitting = true;
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;   // static event: it would keep us alive
        SetHotkey(false);
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_quitting) e.Cancel = true;     // Alt+F4 while typing must not remove the island
        base.OnClosing(e);
    }

    sealed class Removal(Action remove) : IDisposable
    {
        Action? _remove = remove;
        public void Dispose() { _remove?.Invoke(); _remove = null; }
    }
}

static class DispatcherExtensions
{
    /// Runs now when already on the UI thread, otherwise posts.
    public static void VerifyThen(this System.Windows.Threading.Dispatcher dispatcher, Action action)
    {
        if (dispatcher.CheckAccess()) action();
        else dispatcher.InvokeAsync(() => Log.Try("island call", action));
    }
}
