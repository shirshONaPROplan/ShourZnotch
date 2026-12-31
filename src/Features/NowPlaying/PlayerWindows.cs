using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace ShourZnotch.Features.NowPlaying;

/// Which program a media session belongs to, and bringing its window forward.
static class PlayerWindows
{
    static readonly string[] Browsers = { "chrome", "msedge", "firefox", "brave", "opera", "comet" };

    /// Process name (no ".exe") behind a session's app id; null when it cannot be told.
    public static string? ProcessNameFor(string appId)
    {
        if (appId.Length == 0) return null;
        if (MediaService.IsSpotify(appId)) return "Spotify";
        if (appId.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return Path.GetFileNameWithoutExtension(appId);
        // browsers use short ids of their own
        foreach (var name in Browsers)
            if (appId.Equals(name, StringComparison.OrdinalIgnoreCase)) return name;
        if (appId.Equals("308046B0AF4A39CB", StringComparison.OrdinalIgnoreCase)) return "firefox";
        return null;
    }

    public static bool IsBrowser(string processName) => Browsers.Contains(processName, StringComparer.OrdinalIgnoreCase);

    /// True if the program in front is the one playing, so the island should step aside. Never for a browser:
    /// we cannot tell which tab is playing.
    public static bool IsInFront(string appId, string foregroundProcess)
    {
        var name = ProcessNameFor(appId);
        return name != null && !IsBrowser(name) && name.Equals(foregroundProcess, StringComparison.OrdinalIgnoreCase);
    }

    /// Brings the player forward, starting it if that is the only way. False: there is nothing to open.
    public static bool Open(string appId, Action<string> log)
    {
        try
        {
            var name = ProcessNameFor(appId);
            nint window = name == null ? 0 : FindWindow(name);
            if (window != 0)
            {
                if (IsIconic(window)) ShowWindow(window, 9 /* SW_RESTORE */);
                if (SetForegroundWindow(window)) return true;
                log($"media: Windows did not let {name} come forward");
            }
            // Spotify in the tray has no window: its own link brings it back
            if (MediaService.IsSpotify(appId)) { Process.Start(new ProcessStartInfo("spotify:") { UseShellExecute = true })?.Dispose(); return true; }
            if (appId.Contains('!')) { Process.Start("explorer.exe", $"shell:AppsFolder\\{appId}").Dispose(); return true; }
            return window != 0;
        }
        catch (Exception ex)
        {
            log($"media: could not open the player: {ex.Message}");
            return false;
        }
    }

    /// The first visible, titled, ordinary window of a process with this name (top of the z-order first).
    static nint FindWindow(string processName)
    {
        var ids = new HashSet<uint>();
        foreach (var process in Process.GetProcessesByName(processName))
        {
            ids.Add((uint)process.Id);
            process.Dispose();
        }
        if (ids.Count == 0) return 0;

        nint found = 0;
        EnumWindowsProc callback = (window, _) =>
        {
            GetWindowThreadProcessId(window, out uint id);
            if (!ids.Contains(id) || !IsWindowVisible(window) || GetWindowTextLengthW(window) == 0) return true;
            if ((GetWindowLongPtr(window, -20 /* GWL_EXSTYLE */) & 0x80 /* WS_EX_TOOLWINDOW */) != 0) return true;
            found = window;
            return false;
        };
        EnumWindows(callback, 0);
        GC.KeepAlive(callback);
        return found;
    }

    delegate bool EnumWindowsProc(nint window, nint lParam);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc callback, nint lParam);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextLengthW(nint window);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern long GetWindowLongPtr(nint window, int index);
}
