using System.Collections;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace ShourZnotch.Features.Downloads;

/// The recent files File Explorer's Home shows, wherever they are. Windows keeps the list; it drops a shortcut in its
/// Recent folder for each file opened or saved, and that is the signal to read the list again.
sealed class RecentFiles : IDisposable
{
    const string Home = "shell:::{679f85cb-0220-4080-b29b-5540cc05aab6}";

    readonly FileSystemWatcher? _watcher;
    readonly Timer _soon;
    readonly object _gate = new();

    /// `read` runs on a thread of its own, as the shell asks for; `found` is called there too.
    public RecentFiles(string folder, Func<List<DownloadItem>> read, Action<List<DownloadItem>> found, Action<string> log)
    {
        _soon = new Timer(_ =>
        {
            var thread = new Thread(() =>
            {
                // one at a time, so that an older answer never lands after a newer one
                try { lock (_gate) found(read()); }
                catch (Exception ex) { log($"Recent files: {ex.GetType().Name}"); }      // no file names in the log
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        });
        try
        {
            _watcher = new FileSystemWatcher(folder, "*.lnk") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite };
            _watcher.Created += (_, _) => Again();
            _watcher.Changed += (_, _) => Again();
            _watcher.Renamed += (_, _) => Again();
            _watcher.Deleted += (_, _) => Again();
            _watcher.Error += (_, _) => Again();
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) { log($"Recent files: {ex.GetType().Name}"); }
        Again();
    }

    /// Read again shortly; Windows writes its shortcuts in bursts.
    public void Again()
    {
        try { _soon.Change(400, Timeout.Infinite); }
        catch (ObjectDisposedException) { }
    }

    /// Downloads and files opened anywhere, newest first, each once.
    public static List<DownloadItem> Merge(IEnumerable<DownloadItem> downloads, IEnumerable<DownloadItem> opened) =>
        downloads.Concat(opened).OrderByDescending(i => i.Written).DistinctBy(i => i.Path, StringComparer.OrdinalIgnoreCase)
            .Take(DownloadList.Kept).ToList();

    /// Newest first, with the time each was last opened. Needs a single-threaded apartment.
    public static List<DownloadItem> Read()
    {
        var found = new List<DownloadItem>();
        if (Type.GetTypeFromProgID("Shell.Application") is not { } type || Activator.CreateInstance(type) is not { } shell) return found;
        try
        {
            if (Call(shell, "NameSpace", BindingFlags.InvokeMethod, Home) is not { } home) return found;
            if (Call(home, "Items", BindingFlags.InvokeMethod) is not IEnumerable items) return found;
            foreach (var item in items)
            {
                if (Call(item, "Path", BindingFlags.GetProperty) is not string path || DownloadList.Ignored(path)) continue;
                var file = new FileInfo(path);
                if (!file.Exists) continue;      // the list has folders too, and files can have gone since
                if (Call(item, "ExtendedProperty", BindingFlags.InvokeMethod, "System.DateAccessed") is not DateTime opened) continue;
                found.Add(new DownloadItem(path, file.Length, DateTime.SpecifyKind(opened, DateTimeKind.Utc).ToLocalTime()));
                if (found.Count == DownloadList.Kept) break;
            }
        }
        finally { Marshal.FinalReleaseComObject(shell); }
        return found;
    }

    static object? Call(object on, string name, BindingFlags kind, params object[] arguments) =>
        on.GetType().InvokeMember(name, kind, null, on, arguments);

    public void Dispose()
    {
        _watcher?.Dispose();
        _soon.Dispose();
    }
}
