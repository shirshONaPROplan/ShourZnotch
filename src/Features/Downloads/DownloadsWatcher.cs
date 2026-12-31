using System.IO;
using System.Runtime.InteropServices;

namespace ShourZnotch.Features.Downloads;

public sealed record DownloadItem(string Path, long Size, DateTime Written)
{
    public string Name => System.IO.Path.GetFileName(Path);
}

/// What the file looks like right now. Null from the probe = it is not there (or is a folder).
public readonly record struct FileState(long Size, DateTime Written, bool Hidden);

/// Decides when a download has finished and keeps the newest files. No OS calls; time and files are passed in.
public sealed class DownloadList
{
    public const int Kept = 20;
    public static readonly TimeSpan Steady = TimeSpan.FromSeconds(1.5), EmptyGivenUp = TimeSpan.FromMinutes(5);
    static readonly string[] Partial = { ".crdownload", ".part", ".tmp", ".partial", ".opdownload", ".download" };

    readonly Dictionary<string, (long Size, DateTime Since)> _pending = new(StringComparer.OrdinalIgnoreCase);
    readonly List<DownloadItem> _recent = new();

    /// Newest first.
    public IReadOnlyList<DownloadItem> Recent => _recent;
    public bool Waiting => _pending.Count > 0;

    public static bool Ignored(string path)
    {
        var name = System.IO.Path.GetFileName(path);
        if (name.Length == 0 || name.StartsWith("~$") || name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) return true;
        return Partial.Contains(System.IO.Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);
    }

    /// Files already there when ShourZnotch starts.
    public void Seed(IEnumerable<DownloadItem> items)
    {
        foreach (var item in items.OrderByDescending(i => i.Written))
            if (!Ignored(item.Path) && _recent.Count < Kept && !_recent.Any(r => Same(r.Path, item.Path))) _recent.Add(item);
    }

    /// A file appeared, was renamed to this, or was written to.
    public void Touched(string path, DateTime now)
    {
        if (Ignored(path)) return;
        if (!_pending.ContainsKey(path)) _pending[path] = (-1, now);
    }

    public bool Removed(string path)
    {
        _pending.Remove(path);
        return _recent.RemoveAll(r => Same(r.Path, path)) > 0;
    }

    /// Returns the files that have just finished: there, not empty, and the same size for 1.5 s.
    public List<DownloadItem> Poll(DateTime now, Func<string, FileState?> probe)
    {
        var finished = new List<DownloadItem>();
        foreach (var (path, seen) in _pending.ToArray())
        {
            if (probe(path) is not { } state || state.Hidden) { _pending.Remove(path); continue; }
            if (state.Size != seen.Size) { _pending[path] = (state.Size, now); continue; }
            if (state.Size == 0 && now - seen.Since >= EmptyGivenUp) { _pending.Remove(path); continue; }
            if (now - seen.Since < Steady || state.Size == 0) continue;
            _pending.Remove(path);
            var item = new DownloadItem(path, state.Size, state.Written);
            var old = _recent.FindIndex(r => Same(r.Path, path));
            if (old >= 0)
            {
                bool unchanged = _recent[old].Size == item.Size;     // touched again (opened, scanned): not news
                _recent.RemoveAt(old);
                if (unchanged) { _recent.Insert(old, item); continue; }
            }
            _recent.Insert(0, item);
            finished.Add(item);
        }
        if (_recent.Count > Kept) _recent.RemoveRange(Kept, _recent.Count - Kept);
        return finished;
    }

    static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
}

/// The user's Downloads folder, watched. Events arrive on background threads.
sealed class DownloadsWatcher : IDisposable
{
    readonly FileSystemWatcher _watcher;

    public DownloadsWatcher(string folder, Action<string> touched, Action<string> removed, Action overflowed)
    {
        _watcher = new FileSystemWatcher(folder)
        {
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
            InternalBufferSize = 64 * 1024,
            IncludeSubdirectories = true,
        };
        // a browser writes to its part file many times a second: those never leave this thread
        void Touched(string path) { if (!DownloadList.Ignored(path) && IsDownload(folder, path)) touched(path); }
        _watcher.Created += (_, e) => Touched(e.FullPath);
        _watcher.Changed += (_, e) => Touched(e.FullPath);
        _watcher.Renamed += (_, e) => { if (!DownloadList.Ignored(e.OldFullPath)) removed(e.OldFullPath); Touched(e.FullPath); };
        _watcher.Deleted += (_, e) => { if (!DownloadList.Ignored(e.FullPath)) removed(e.FullPath); };
        _watcher.Error += (_, _) => overflowed();
        _watcher.EnableRaisingEvents = true;
    }

    /// The Downloads folder wherever the user has moved it (FOLDERID_Downloads).
    public static string? Folder()
    {
        var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        if (SHGetKnownFolderPath(in id, 0, 0, out var pointer) != 0) return null;
        try { return Marshal.PtrToStringUni(pointer); }
        finally { Marshal.FreeCoTaskMem(pointer); }
    }

    public static FileState? Probe(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return null;
            return new FileState(info.Length, info.LastWriteTime, (info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// The top folder takes every file; a subfolder only what Windows marks as downloaded, as project and build
    /// files are written there all day. Browsers save into subfolders when they ask where to put a file.
    public static bool IsDownload(string folder, string path) =>
        string.Equals(Path.GetDirectoryName(path), Path.TrimEndingDirectorySeparator(folder), StringComparison.OrdinalIgnoreCase)
        || File.Exists(path + ":Zone.Identifier");

    /// The newest files already in the folder and below (names, sizes and times only). Not for the UI thread.
    public static List<DownloadItem> Newest(string folder)
    {
        try
        {
            // hidden and system files are left out by the enumeration itself
            return new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true })
                .Where(f => !DownloadList.Ignored(f.FullName))
                .OrderByDescending(f => f.LastWriteTime).Where(f => IsDownload(folder, f.FullName)).Take(DownloadList.Kept)
                .Select(f => new DownloadItem(f.FullName, f.Length, f.LastWriteTime)).ToList();
        }
        catch (IOException) { return new(); }
        catch (UnauthorizedAccessException) { return new(); }
    }

    public void Dispose() => _watcher.Dispose();

    [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath(in Guid id, uint flags, nint token, out nint path);
}
