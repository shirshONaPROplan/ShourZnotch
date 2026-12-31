using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace ShourZnotch.Features.Privacy;

/// What Windows records about who is using the microphone, the camera and the location. Read only.
static class ConsentStore
{
    public const string Root = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\";

    /// Key: the registry key name. Start and Stop: FILETIMEs; Stop is 0 while in use.
    public readonly record struct Entry(string Key, long Start, long Stop, bool Packaged);

    public static List<Entry> Read(string capability)
    {
        var list = new List<Entry>();
        using var root = Registry.CurrentUser.OpenSubKey(Root + capability);
        if (root == null) return list;
        foreach (var name in root.GetSubKeyNames())
        {
            if (name == "NonPackaged")
            {
                using var others = root.OpenSubKey(name);
                if (others == null) continue;
                foreach (var app in others.GetSubKeyNames()) Add(others, app, false);
            }
            else Add(root, name, true);
        }
        return list;

        void Add(RegistryKey parent, string name, bool packaged)
        {
            using var key = parent.OpenSubKey(name);
            if (key?.GetValue("LastUsedTimeStart") is long start && key.GetValue("LastUsedTimeStop") is long stop)
                list.Add(new Entry(name, start, stop, packaged));
        }
    }

    /// The name of the app using the device now (the one that started last), or null.
    /// A crashed program leaves its entry behind, so an ordinary program must also still be running.
    public static string? InUse(IEnumerable<Entry> entries, Func<string, bool> isRunning)
    {
        foreach (var e in entries.Where(e => e.Start != 0 && e.Stop == 0).OrderByDescending(e => e.Start))
        {
            if (e.Packaged)
            {
                // "Microsoft.WindowsCamera_8wekyb3d8bbwe" reads as "WindowsCamera"
                var family = e.Key.Split('_')[0];
                return family[(family.LastIndexOf('.') + 1)..];
            }
            var path = e.Key.Replace('#', '\\');
            var name = Path.GetFileNameWithoutExtension(path);
            if (name.Length > 0 && isRunning(name)) return name;
        }
        return null;
    }

    public static bool IsRunning(string processName)
    {
        var found = Process.GetProcessesByName(processName);
        foreach (var p in found) p.Dispose();
        return found.Length > 0;
    }

    public static string? Now(string capability)
    {
        try { return InUse(Read(capability), IsRunning); }
        catch { return null; }
    }
}

/// Waits on the registry on one background thread; nothing is polled while no app is using anything.
sealed class CapabilityWatcher : IDisposable
{
    static readonly string[] Capabilities = { "microphone", "webcam", "location" };

    readonly ManualResetEvent _stop = new(false);
    readonly Action<string?, string?, string?> _changed;
    readonly Action<string> _log;
    readonly Thread _thread;

    /// changed(microphone app, camera app, location app), on the watcher thread.
    public CapabilityWatcher(Action<string?, string?, string?> changed, Action<string> log)
    {
        _changed = changed;
        _log = log;
        _thread = new Thread(Run) { IsBackground = true, Name = "privacy watcher" };
        _thread.Start();
    }

    void Run()
    {
        var keys = new RegistryKey?[Capabilities.Length];
        var events = Capabilities.Select(_ => new AutoResetEvent(false)).ToArray();
        try
        {
            for (int i = 0; i < Capabilities.Length; i++)
            {
                keys[i] = Registry.CurrentUser.OpenSubKey(ConsentStore.Root + Capabilities[i]);
                Arm(keys[i], events[i]);
            }
            var handles = new WaitHandle[] { _stop }.Concat(events).ToArray();
            (string?, string?, string?) last = (null, null, null);
            while (true)
            {
                var now = (ConsentStore.Now(Capabilities[0]), ConsentStore.Now(Capabilities[1]), ConsentStore.Now(Capabilities[2]));
                if (now != last)
                {
                    last = now;
                    _changed(now.Item1, now.Item2, now.Item3);
                }
                // a program that is killed leaves the registry as it was, so look again while something is in use
                bool busy = now != (null, null, null);
                int woke = WaitHandle.WaitAny(handles, busy ? 5000 : Timeout.Infinite);
                if (woke == 0) return;
                if (woke == WaitHandle.WaitTimeout) continue;
                // ask again before reading, so that nothing slips between the two
                Arm(keys[woke - 1], events[woke - 1]);
                if (_stop.WaitOne(100)) return;
            }
        }
        catch (Exception ex) { _log($"privacy: {ex.Message}"); }
        finally
        {
            foreach (var key in keys) key?.Dispose();
            foreach (var e in events) e.Dispose();
        }
    }

    static void Arm(RegistryKey? key, AutoResetEvent signal)
    {
        // 1 = subkeys added or removed, 4 = values changed
        if (key != null) RegNotifyChangeKeyValue(key.Handle, true, 1 | 4, signal.SafeWaitHandle, true);
    }

    [DllImport("advapi32.dll")]
    static extern int RegNotifyChangeKeyValue(SafeRegistryHandle key, [MarshalAs(UnmanagedType.Bool)] bool subtree, int filter,
        SafeWaitHandle signal, [MarshalAs(UnmanagedType.Bool)] bool asynchronous);

    public void Dispose()
    {
        _stop.Set();
        if (_thread.Join(2000)) _stop.Dispose();
    }
}
