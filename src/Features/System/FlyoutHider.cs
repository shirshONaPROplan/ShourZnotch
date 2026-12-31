using System.Runtime.InteropServices;
using System.Text;
using ShourZnotch.Core;

namespace ShourZnotch.Features.Computer;

/// Windows draws its own brightness pop-up in a small window of Explorer's at the bottom middle of the screen. This
/// gives that one window an empty shape, so nothing of it is drawn, and hands the shape back when asked to stop.
/// Nothing is closed, moved or injected.
sealed class FlyoutHider : IDisposable
{
    const string Class = "XamlExplorerHostIslandWindow";
    const uint Show = 0x8002, Moved = 0x800B, OutOfContext = 0, SkipOwn = 2;

    readonly Action<string> _log;
    readonly HashSet<nint> _hidden = new();
    readonly Func<bool> _wanted;
    readonly Callback _callback;        // held, so that it is not collected while Windows still calls it
    nint _hook;
    bool _told;

    delegate void Callback(nint hook, uint what, nint window, int item, int child, uint thread, uint time);

    /// wanted: false while ShourZnotch's own bar cannot show (a full-screen program), when Windows' should stay.
    public FlyoutHider(Func<bool> wanted, Action<string> log)
    {
        _wanted = wanted;
        _log = log;
        _callback = (_, _, window, item, _, _, _) => { if (item == 0 && window != 0) Look(window); };
        GetWindowThreadProcessId(FindWindow("Shell_TrayWnd", null), out uint explorer);
        _hook = SetWinEventHook(Show, Moved, 0, _callback, explorer, 0, OutOfContext | SkipOwn);
        Sweep();
    }

    /// Finds the pop-up's window if it is already there: it lives in a layer the usual listing leaves out.
    public void Sweep()
    {
        for (nint window = 0; (window = FindWindowEx(0, window, Class, null)) != 0;) Look(window);
    }

    /// Small, and at the bottom middle of its screen: the same kind of window also carries big things (snap layouts).
    internal static bool IsFlyout(int left, int top, int width, int height, int screenLeft, int screenWidth, int screenBottom, double dpi) =>
        width > 0 && height > 0 && width <= 420 * dpi && height <= 130 * dpi
        && Math.Abs(left + width / 2.0 - (screenLeft + screenWidth / 2.0)) < 60 * dpi && screenBottom - top < 260 * dpi;

    void Look(nint window)
    {
        var name = new StringBuilder(64);
        if (GetClassName(window, name, 64) == 0 || name.ToString() != Class || !GetWindowRect(window, out var r)) return;
        var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2)).Bounds;
        double dpi = Math.Max(1, GetDpiForWindow(window) / 96.0);
        if (_wanted() && IsFlyout(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, screen.Left, screen.Width, screen.Bottom, dpi))
        {
            if (_hidden.Contains(window)) return;
            bool done = SetWindowRgn(window, CreateRectRgn(0, 0, 0, 0), true) != 0;       // Windows owns the shape now
            if (done) _hidden.Add(window);
            if (!_told) _log(done ? "Brightness pop-up of Windows hidden" : "Brightness pop-up of Windows could not be hidden");
            _told = true;
        }
        else if (_hidden.Remove(window)) SetWindowRgn(window, 0, true);        // grown into something else: give it back
    }

    public void Dispose()
    {
        if (_hook != 0) UnhookWinEvent(_hook);
        _hook = 0;
        foreach (var window in _hidden) SetWindowRgn(window, 0, true);
        _hidden.Clear();
    }

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern nint SetWinEventHook(uint from, uint to, nint module, Callback callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint FindWindow(string name, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint FindWindowEx(nint parent, nint after, string name, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(nint window, StringBuilder name, int size);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint window, out RECT rect);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] static extern int SetWindowRgn(nint window, nint region, bool redraw);
    [DllImport("gdi32.dll")] static extern nint CreateRectRgn(int left, int top, int right, int bottom);
}
