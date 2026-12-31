using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;
using IOPath = System.IO.Path;

namespace ShourZnotch.Features.Tools;

sealed class ShelfItem(string path)
{
    public string Path { get; } = path;
    public bool Missing { get; set; }
    public bool Folder { get; set; }
    public ImageSource? Thumbnail { get; set; }
    public bool ThumbnailAsked { get; set; }
    public string Name => IOPath.GetFileName(Path.TrimEnd('\\', '/')) is { Length: > 0 } name ? name : Path;
}

/// The list behind the shelf: paths only. It never copies, moves or deletes the files it points to.
sealed class ShelfStore
{
    public const int Limit = 50;

    readonly string? _file;
    readonly Action<string> _log;
    readonly List<ShelfItem> _items = new();

    /// file null = memory only (samples).
    public ShelfStore(string? file, Action<string>? log = null)
    {
        _file = file;
        _log = log ?? (_ => { });
        if (file == null) return;
        foreach (var path in SafeFile.Load<List<string>>(file, _log) ?? new())
            if (!string.IsNullOrWhiteSpace(path) && Find(path) == null && _items.Count < Limit) _items.Add(new ShelfItem(path));
    }

    public IReadOnlyList<ShelfItem> Items => _items;
    public event Action? Changed;

    ShelfItem? Find(string path) => _items.Find(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase));

    /// New items go to the front, in the order given. Returns how many were added.
    public int Add(IEnumerable<string> paths)
    {
        int added = 0;
        foreach (var raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string path;
            try { path = IOPath.GetFullPath(raw); }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { continue; }
            if (Find(path) != null) continue;
            _items.Insert(Math.Min(added, _items.Count), new ShelfItem(path));
            added++;
            if (added == Limit) break;
        }
        if (added == 0) return 0;
        if (_items.Count > Limit) _items.RemoveRange(Limit, _items.Count - Limit);
        Save();
        return added;
    }

    public void Remove(IEnumerable<ShelfItem> items)
    {
        bool any = false;
        foreach (var item in items.ToList()) any |= _items.Remove(item);
        if (any) Save();
    }

    public void Clear() => Remove(_items.ToList());

    public void RemoveMissing() => Remove(_items.Where(i => i.Missing).ToList());

    void Save()
    {
        if (_file != null)
        {
            try { SafeFile.Save(_file, _items.Select(i => i.Path).ToList()); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log($"Shelf not saved: {ex.Message}"); }
        }
        Changed?.Invoke();
    }

    /// Looks at the disk, away from the UI thread because a network drive can take seconds. True = something changed.
    public async Task<bool> RefreshAsync()
    {
        var items = _items.ToList();
        var found = await Task.Run(() => items.Select(i => (Item: i, Folder: Directory.Exists(i.Path), File: File.Exists(i.Path))).ToList());
        bool changed = false;
        foreach (var (item, folder, file) in found)
        {
            bool missing = !folder && !file;
            if (item.Missing != missing || item.Folder != folder)
            {
                item.Missing = missing; item.Folder = folder; changed = true;
                if (!missing && item.Thumbnail == null) item.ThumbnailAsked = false;
            }
        }
        return changed;
    }
}

static class ShelfFiles
{
    static readonly string[] Pictures = { ".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff", ".gif", ".jfif" };

    public static bool IsPicture(string path) => Pictures.Contains(IOPath.GetExtension(path).ToLowerInvariant());

    public static string Glyph(ShelfItem item) => item.Folder ? "\uE8B7" : IsPicture(item.Path) ? "\uE91B" : "\uE8A5";

    /// The Explorer thumbnail (or file type icon), decoded and frozen; null if Windows has none.
    public static async Task<ImageSource?> ThumbnailAsync(string path, bool folder)
    {
        try
        {
            return await Task.Run(async () =>
            {
                using var thumbnail = folder
                    ? await (await StorageFolder.GetFolderFromPathAsync(path)).GetThumbnailAsync(ThumbnailMode.SingleItem, 160)
                    : await (await StorageFile.GetFileFromPathAsync(path)).GetThumbnailAsync(ThumbnailMode.SingleItem, 160);
                if (thumbnail == null || thumbnail.Size == 0 || thumbnail.Size > 8_000_000) return null;
                using var bytes = new MemoryStream();
                using (var stream = thumbnail.AsStreamForRead()) await stream.CopyToAsync(bytes);
                bytes.Position = 0;
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = bytes;
                image.DecodePixelWidth = 160;
                image.EndInit();
                image.Freeze();
                return (ImageSource)image;
            });
        }
        catch (Exception)
        {
            return null;        // no thumbnail is not worth a log line per file: the tile shows a symbol instead
        }
    }

    /// "name (converted).jpg" beside the original, numbered if that exists already.
    static FileStream CreateBeside(string source, string extension, out string target)
    {
        var folder = IOPath.GetDirectoryName(source)!;
        var name = IOPath.GetFileNameWithoutExtension(source);
        for (int i = 1; ; i++)
        {
            target = IOPath.Combine(folder, i == 1 ? $"{name} (converted){extension}" : $"{name} (converted {i}){extension}");
            try { return new FileStream(target, FileMode.CreateNew, FileAccess.Write); }     // never overwrites
            catch (IOException) when (i < 100 && (File.Exists(target) || Directory.Exists(target))) { }
        }
    }

    /// Writes a JPG or PNG copy beside the original and returns its path. Call away from the UI thread.
    public static string Convert(string source, bool jpg)
    {
        BitmapSource picture;
        int orientation = 1;
        using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var frame = decoder.Frames[0];
            try
            {
                if (frame.Metadata is BitmapMetadata meta && meta.ContainsQuery("/app1/ifd/{ushort=274}")
                    && meta.GetQuery("/app1/ifd/{ushort=274}") is ushort value) orientation = value;
            }
            catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or ArgumentException) { }
            picture = frame;
        }

        // phone photos are often stored sideways with a note saying so; the note is lost on saving, so turn the pixels
        double angle = orientation switch { 3 => 180, 6 => 90, 8 => 270, _ => 0 };
        if (angle != 0) picture = new TransformedBitmap(picture, new RotateTransform(angle));
        if (jpg) picture = OnWhite(picture);

        BitmapEncoder encoder = jpg ? new JpegBitmapEncoder { QualityLevel = 92 } : new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(picture));
        using var output = CreateBeside(source, jpg ? ".jpg" : ".png", out var target);
        try { encoder.Save(output); }
        catch
        {
            output.Dispose();
            File.Delete(target);        // only the half written copy we just made
            throw;
        }
        return target;
    }

    /// JPG has no transparency: without this, see-through parts of a drawing turn black.
    static BitmapSource OnWhite(BitmapSource source)
    {
        var bgra = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int w = bgra.PixelWidth, h = bgra.PixelHeight, stride = w * 4;
        var pixels = new byte[(long)stride * h];
        bgra.CopyPixels(pixels, stride, 0);
        for (long i = 0; i < pixels.Length; i += 4)
        {
            int a = pixels[i + 3];
            if (a == 255) continue;
            for (int c = 0; c < 3; c++) pixels[i + c] = (byte)((pixels[i + c] * a + 255 * (255 - a)) / 255);
            pixels[i + 3] = 255;
        }
        var flat = BitmapSource.Create(w, h, source.DpiX, source.DpiY, PixelFormats.Bgr32, null, pixels, stride);
        flat.Freeze();
        return flat;
    }
}
