using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using Path = System.IO.Path;

using System.Windows;
using System.Windows.Media;
namespace ShourZnotch.Features.Screenshots;

/// A picture file that has just finished being written, with its small picture. Order counts the files as they
/// appear, so that a slow older one never replaces a newer one.
public sealed record Shot(string Path, BitmapSource Picture, long Order, string Title = "Screenshot");

/// The Screenshots folder, watched. It is never listed: only the files Windows says are new or renamed are looked at.
/// The ready call arrives on a background thread.
sealed class ScreenshotWatcher : IDisposable
{
    public const int ThumbnailWidth = 240;
    public static readonly TimeSpan Fresh = TimeSpan.FromSeconds(10), GiveUp = TimeSpan.FromSeconds(5),
        Between = TimeSpan.FromMilliseconds(150);

    readonly FileSystemWatcher _watcher;
    readonly CancellationTokenSource _stop = new();
    readonly object _gate = new();
    readonly HashSet<string> _waiting = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, (DateTime Written, long Size)> _told = new(StringComparer.OrdinalIgnoreCase);
    readonly Action<Shot> _ready;
    readonly Action<string> _log;
    static long _order;                     // shared: the newest card wins, whichever folder it came from
    readonly bool _exports;
    readonly string _title;
    readonly TimeSpan _giveUp;

    /// exports: PDFs count too, under another title, and a big file may take a minute to be written.
    public ScreenshotWatcher(string folder, Action<Shot> ready, Action<string> log, bool exports = false)
    {
        _exports = exports;
        _title = exports ? "Export ready" : "Screenshot";
        _giveUp = exports ? TimeSpan.FromSeconds(60) : GiveUp;
        _ready = ready;
        _log = log;
        _watcher = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.FileName, InternalBufferSize = 64 * 1024 };
        if (exports)
        {
            // saving over the same name raises no Created; a repeat of the same version is dropped by First
            _watcher.NotifyFilter |= NotifyFilters.LastWrite;
            _watcher.Changed += (_, e) => Seen(e.FullPath);
        }
        _watcher.Created += (_, e) => Seen(e.FullPath);
        _watcher.Renamed += (_, e) => Seen(e.FullPath);
        _watcher.Error += (_, e) => _log($"Screenshots: watching the folder failed ({e.GetException().GetType().Name})");
        _watcher.EnableRaisingEvents = true;
    }

    /// The Screenshots folder wherever Windows keeps it, for example inside OneDrive (FOLDERID_Screenshots).
    public static string? Folder()
    {
        var id = new Guid("B7BEDE81-DF94-4682-A7D8-57A52620B86F");
        nint pointer = 0;
        try { return SHGetKnownFolderPath(in id, 0, 0, out pointer) == 0 ? Marshal.PtrToStringUni(pointer) : null; }
        finally { Marshal.FreeCoTaskMem(pointer); }
    }

    public static bool IsPdf(string path) => Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase);

    /// The picture for a PDF: a white sheet that says what it is.
    static BitmapSource Page()
    {
        var sheet = new DrawingVisual();
        using (var dc = sheet.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 240, 150));
            dc.DrawText(new FormattedText("PDF", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), 56,
                Brushes.Firebrick, 1.0), new Point(66, 36));
        }
        var picture = new RenderTargetBitmap(240, 150, 96, 96, PixelFormats.Pbgra32);
        picture.Render(sheet);
        picture.Freeze();
        return picture;
    }

    public static bool IsPicture(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg";

    /// The whole picture is read now, so the file is free again afterwards. Width 0 = full size.
    public static BitmapSource Decode(Stream file, int width)
    {
        file.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = file;
        if (width > 0) image.DecodePixelWidth = width;
        image.EndInit();
        image.Freeze();
        return image;
    }

    void Seen(string path)
    {
        if (!IsPicture(path) && !(_exports && IsPdf(path))) return;
        long order;
        lock (_gate)
        {
            if (!_waiting.Add(path)) return;
            order = Interlocked.Increment(ref _order);
        }
        var stop = _stop.Token;
        _ = Task.Run(async () =>
        {
            try { await Wait(path, order, stop); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { _log($"Screenshots: {ex.GetType().Name}"); }
            finally { lock (_gate) _waiting.Remove(path); }
        });
    }

    /// Ready means: written within the last 10 s, can be opened, the same size twice, and reads as a picture.
    async Task Wait(string path, long order, CancellationToken stop)
    {
        var clock = Stopwatch.StartNew();
        long size = -1;
        while (!stop.IsCancellationRequested)
        {
            var info = new FileInfo(path);
            if (!info.Exists) return;                     // gone or renamed: a new name has its own event
            // looked at before the file is opened: opening an old OneDrive file could download it
            // a big export is held open while written, and its time lags behind: it gets as long as the wait itself
            if (DateTime.UtcNow - info.LastWriteTimeUtc >= (_exports ? _giveUp : Fresh)) return;
            try
            {
                // not shared for writing: this fails while the program saving it still has it open
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                long now = file.Length;
                if (now > 0 && now == size)
                {
                    var picture = IsPdf(path) ? Page() : Decode(file, ThumbnailWidth);
                    if (First(path, info.LastWriteTimeUtc, now) && !stop.IsCancellationRequested) _ready(new Shot(path, picture, order, _title));
                    return;
                }
                size = now;
            }
            catch (Exception) { size = -1; }              // locked, or not a whole picture yet: look again
            if (clock.Elapsed >= _giveUp)
            {
                _log("Screenshots: a new file stayed locked or unreadable for 5 s and was left alone");
                return;
            }
            await Task.Delay(Between, stop);
        }
    }

    /// False if this very version of the file has already been shown (Windows can report one file twice).
    bool First(string path, DateTime written, long size)
    {
        lock (_gate)
        {
            if (_told.TryGetValue(path, out var told) && told == (written, size)) return false;
            if (_told.Count >= 50) _told.Clear();
            _told[path] = (written, size);
            return true;
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _watcher.Dispose();
    }

    [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath(in Guid id, uint flags, nint token, out nint path);
}
