using System.Diagnostics;
using System.Windows.Threading;

namespace ShourZnotch.Core;

enum WindowMode { Normal, Maximised, FullScreen }

/// Watches what is under the island on its screen, and which program is in front.
sealed class WindowWatcher : IForegroundWatcher, IDisposable
{
    readonly Native.WinEventProc _proc;          // kept in a field so that it is never collected
    readonly List<nint> _hooks = new();
    readonly DispatcherTimer _check = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(120) };
    readonly DispatcherTimer _safety = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(2) };
    readonly DispatcherTimer _settle = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(120) };
    readonly Dictionary<uint, string> _names = new();
    readonly uint _own = (uint)Environment.ProcessId;
    nint _locationHook;
    bool _ownInFront;

    public WindowWatcher()
    {
        _proc = OnEvent;
        _check.Tick += (_, _) => { _check.Stop(); Log.Try("window mode", Check); };
        _safety.Tick += (_, _) => Log.Try("window mode", () => { Check(); if (_ownInFront || Native.GetForegroundWindow() != Hwnd) Foreground(); });
        _settle.Tick += (_, _) => { _settle.Stop(); Log.Try("foreground", Foreground); };
    }

    /// The island's screen; 0 = the primary one.
    public Func<nint> Screen { get; set; } = () => 0;
    public WindowMode Mode { get; private set; }
    public event Action? ModeChanged;
    /// Whether the window under the island is Chrome's.
    public bool OverChrome { get; private set; }
    public event Action? OverChromeChanged;
    /// Programs that hide the island completely, and whether every full-screen program does.
    public Func<(IReadOnlyCollection<string> Programs, bool AnyFullScreen)> Rules { get; set; } = () => (Array.Empty<string>(), true);

    public string ProcessName { get; private set; } = "";
    public nint Hwnd { get; private set; }
    public event EventHandler? Changed;

    /// Light mode: the safety check runs less often.
    public void Relax(bool light) => _safety.Interval = TimeSpan.FromSeconds(light ? 5 : 2);

    public void Start()
    {
        Hook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND);
        Hook(Native.EVENT_SYSTEM_MOVESIZEEND, Native.EVENT_SYSTEM_MOVESIZEEND);
        Hook(Native.EVENT_SYSTEM_MINIMIZESTART, Native.EVENT_SYSTEM_MINIMIZEEND);
        _safety.Start();
        Foreground();
        Check();
    }

    void Hook(uint min, uint max)
    {
        var hook = Native.SetWinEventHook(min, max, 0, _proc, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
        if (hook != 0) _hooks.Add(hook);
    }

    void OnEvent(nint hook, uint type, nint hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (type == Native.EVENT_OBJECT_LOCATIONCHANGE && (idObject != 0 || idChild != 0)) return;
        if (type == Native.EVENT_SYSTEM_FOREGROUND) { _settle.Stop(); _settle.Start(); }
        if (!_check.IsEnabled) _check.Start();
    }

    /// We are about to hand the keyboard back ourselves: that is not the user turning to another program.
    public void ExpectReturn() => _ownInFront = false;

    /// The foreground window has been stable for 120 ms. Our own windows are ignored, but coming back
    /// from one of them (even to the same window as before) is reported as a change.
    void Foreground()
    {
        nint hwnd = Native.GetForegroundWindow();
        if (hwnd == 0) return;
        uint thread = Native.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == _own) { _ownInFront = true; return; }
        if (hwnd == Hwnd && !_ownInFront) return;
        _ownInFront = false;

        // location changes also fire for every cursor movement, so listen to the front window only
        if (_locationHook != 0) Native.UnhookWinEvent(_locationHook);
        _locationHook = Native.SetWinEventHook(Native.EVENT_OBJECT_LOCATIONCHANGE, Native.EVENT_OBJECT_LOCATIONCHANGE, 0, _proc, pid, thread, Native.WINEVENT_OUTOFCONTEXT);

        _names.Clear();               // process ids are reused, and the hide list relies on the right name
        Hwnd = hwnd;
        ProcessName = NameOf(pid);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    string NameOf(uint pid)
    {
        if (pid == 0) return "";
        if (_names.TryGetValue(pid, out var name)) return name;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            name = process.ProcessName;
        }
        catch { return ""; }          // not remembered: it is asked again next time
        if (_names.Count > 200) _names.Clear();   // process ids are reused
        return _names[pid] = name;
    }

    public void Check()
    {
        var (monitor, work, _) = Native.Screen(Screen());
        int x = (work.Left + work.Right) / 2, y = work.Top + 12;
        var mode = WindowMode.Normal;
        nint found = 0;

        Native.EnumWindows((hwnd, _) =>
        {
            if (!IsReal(hwnd)) return true;
            if (Native.DwmGetWindowAttribute(hwnd, Native.DWMWA_EXTENDED_FRAME_BOUNDS, out Native.RECT rect, 16) != 0 && !Native.GetWindowRect(hwnd, out rect))
                return true;
            if (!rect.Contains(x, y)) return true;

            long style = Native.GetWindowLongPtr(hwnd, Native.GWL_STYLE);
            if (rect.Covers(monitor) && (style & Native.WS_CAPTION) != Native.WS_CAPTION) mode = WindowMode.FullScreen;
            else if (Native.IsZoomed(hwnd) || rect.Covers(work)) mode = WindowMode.Maximised;
            found = hwnd;
            return false;
        }, 0);

        var (programs, any) = Rules();
        uint under = 0;
        if (found != 0) Native.GetWindowThreadProcessId(found, out under);
        Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out uint front);
        bool listed = programs.Count > 0
            && (HideRules.Listed(NameOf(under), programs) || (front != _own && HideRules.Listed(NameOf(front), programs)));
        mode = HideRules.Decide(mode, listed, any);

        bool chrome = found != 0 && NameOf(under).Equals("chrome", StringComparison.OrdinalIgnoreCase);
        if (chrome != OverChrome) { OverChrome = chrome; OverChromeChanged?.Invoke(); }

        if (mode == Mode) return;
        Mode = mode;
        if (Debugging)
            Log.Write($"window mode {mode}: hwnd 0x{found:X} class {(found == 0 ? "-" : Native.ClassName(found))} exstyle 0x{(found == 0 ? 0 : (long)Native.GetWindowLongPtr(found, Native.GWL_EXSTYLE)):X}");
        ModeChanged?.Invoke();
    }

    public static bool Debugging { get; } = Environment.GetEnvironmentVariable("SHOURZNOTCH_DEBUG") == "1";

    /// An ordinary program window: not ours, not hidden, not the desktop or taskbar and not a floating overlay.
    bool IsReal(nint hwnd)
    {
        if (!Native.IsWindowVisible(hwnd) || Native.IsIconic(hwnd)) return false;
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == _own) return false;
        if (Native.DwmGetWindowAttribute(hwnd, Native.DWMWA_CLOAKED, out int cloaked, 4) == 0 && cloaked != 0) return false;
        long ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE);
        if ((ex & (Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE)) != 0) return false;
        if ((ex & Native.WS_EX_LAYERED) != 0 && (ex & Native.WS_EX_TOPMOST) != 0) return false;
        return Native.ClassName(hwnd) is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd");
    }

    public void Dispose()
    {
        _check.Stop(); _safety.Stop(); _settle.Stop();
        foreach (var hook in _hooks) Native.UnhookWinEvent(hook);
        _hooks.Clear();
        if (_locationHook != 0) Native.UnhookWinEvent(_locationHook);
        _locationHook = 0;
    }
}
