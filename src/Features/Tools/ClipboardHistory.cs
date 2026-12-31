using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ShourZnotch.Features.Tools;

enum ClipKind { Text, Picture, Files }

/// One remembered copy. Lives in memory, except that a pinned one may be saved (encrypted, see PinFile).
/// Nothing here is ever written to the log.
sealed class ClipEntry
{
    public required ClipKind Kind { get; init; }
    public string Text { get; init; } = "";
    /// Only until Compress: the picture as it was copied.
    public BitmapSource? Picture { get; set; }
    /// The picture as PNG, at full quality, and a small copy for the list.
    public byte[]? Png { get; private set; }
    public BitmapSource? Thumbnail { get; private set; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    public string[] Files { get; init; } = Array.Empty<string>();
    /// Lets the same picture be recognised again.
    public string Fingerprint { get; init; } = "";
    public DateTime Copied { get; set; }
    /// Kept at the top, past the limits and "Hold to clear". Set through ClipHistory.
    public bool Pinned { get; set; }

    public long Bytes => Kind switch
    {
        ClipKind.Text => Text.Length * 2L,
        ClipKind.Picture => (Png?.Length ?? 0) + (Thumbnail == null ? 0 : (long)Thumbnail.PixelWidth * Thumbnail.PixelHeight * 4),
        _ => Files.Sum(f => f.Length * 2L),
    };

    /// Turns the copied picture into PNG bytes plus a thumbnail and lets the pixels go. Safe on any thread.
    public ClipEntry Compress()
    {
        if (Picture == null) return this;
        var picture = Picture;
        var png = Encode(picture);
        // one enormous picture must not take the whole budget: that one is scaled down
        if (png.Length > ClipHistory.Budget * 3 / 4 && picture.PixelWidth > ClipboardReader.LargeWidth)
            png = Encode(picture = Scale(picture, ClipboardReader.LargeWidth));
        Png = png;
        Describe(picture);
        Picture = null;
        return this;
    }

    void Describe(BitmapSource picture)
    {
        Width = picture.PixelWidth;
        Height = picture.PixelHeight;
        var thumbnail = new WriteableBitmap(Scale(picture, Math.Min(96, picture.PixelWidth)));
        thumbnail.Freeze();
        Thumbnail = thumbnail;
    }

    /// Every word must be in the text or in a file's name, ignoring case. A picture answers to "picture".
    public bool Matches(string[] words) => words.All(word => Kind switch
    {
        ClipKind.Text => Text.Contains(word, StringComparison.OrdinalIgnoreCase),
        ClipKind.Files => Files.Any(f => Path.GetFileName(f.TrimEnd('\\')).Contains(word, StringComparison.OrdinalIgnoreCase)),
        _ => "picture".Contains(word, StringComparison.OrdinalIgnoreCase),
    });

    public SavedPin ToSaved() => new(Kind, Copied, Text, Files, Fingerprint, Png);

    /// A pin read back from disk. Throws if something it needs is missing. Safe on any thread.
    public static ClipEntry FromSaved(SavedPin saved)
    {
        bool whole = saved.Kind switch
        {
            ClipKind.Text => !string.IsNullOrEmpty(saved.Text),
            ClipKind.Files => saved.Files is { Length: > 0 } && saved.Files.All(f => f != null),
            ClipKind.Picture => saved.Png != null && !string.IsNullOrEmpty(saved.Fingerprint),
            _ => false,
        };
        if (!whole) throw new InvalidDataException();
        var entry = new ClipEntry
        {
            Kind = saved.Kind, Copied = saved.Copied, Text = saved.Text ?? "", Files = saved.Files ?? Array.Empty<string>(),
            Fingerprint = saved.Fingerprint ?? "", Pinned = true,
        };
        if (saved.Kind == ClipKind.Picture)
        {
            entry.Png = saved.Png;
            entry.Describe(entry.Decode());     // the PNG is kept as it was, not packed again
        }
        return entry;
    }

    static BitmapSource Scale(BitmapSource source, int width)
    {
        double factor = (double)width / source.PixelWidth;
        var scaled = new TransformedBitmap(source, new ScaleTransform(factor, factor));
        scaled.Freeze();
        return scaled;
    }

    static byte[] Encode(BitmapSource picture)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(picture));
        using var bytes = new MemoryStream();
        encoder.Save(bytes);
        return bytes.ToArray();
    }

    /// The full picture again, for pasting.
    public BitmapSource Decode()
    {
        using var bytes = new MemoryStream(Png!, false);
        var frame = BitmapDecoder.Create(bytes, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        frame.Freeze();
        return frame;
    }

    public bool SameAs(ClipEntry other) => Kind == other.Kind && Kind switch
    {
        ClipKind.Text => Text == other.Text,
        ClipKind.Files => Files.SequenceEqual(other.Files, StringComparer.OrdinalIgnoreCase),
        _ => Fingerprint == other.Fingerprint,
    };

    public override string ToString() => $"{Kind} entry";      // never the content, in case it ends up in a log
}

/// Turns what is on the clipboard into an entry, and back again.
static class ClipboardReader
{
    public const int MaxText = 100_000, LargeWidth = 2560;

    /// Programs (password managers above all) use these to say "do not keep this".
    public const string ExcludeFromMonitors = "ExcludeClipboardContentFromMonitorProcessing",
        ViewerIgnore = "Clipboard Viewer Ignore", AllowedInHistory = "CanIncludeInClipboardHistory";

    /// Set by ShourZnotch on what it puts back itself.
    public const string OwnMark = "ShourZnotch.Clipboard";

    public static bool IsExcluded(IDataObject data)
    {
        if (data.GetDataPresent(ExcludeFromMonitors, false) || data.GetDataPresent(ViewerIgnore, false)) return true;
        if (!data.GetDataPresent(AllowedInHistory, false)) return false;
        // the value is a 4 byte number; anything we cannot read counts as "no"
        return data.GetData(AllowedInHistory, false) switch
        {
            MemoryStream s => s.ToArray().All(b => b == 0),
            byte[] b => b.All(x => x == 0),
            int n => n == 0,
            uint n => n == 0,
            _ => true,
        };
    }

    /// Null = nothing to keep. The exclusion marks are checked before any content is touched.
    /// May throw while another program holds the clipboard; the caller tries again.
    public static ClipEntry? Read(IDataObject data, DateTime now)
    {
        if (IsExcluded(data) || data.GetDataPresent(OwnMark, false)) return null;

        if (data.GetDataPresent(DataFormats.FileDrop, false))
            return data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files
                ? new ClipEntry { Kind = ClipKind.Files, Files = files, Copied = now } : null;

        if (data.GetDataPresent(DataFormats.UnicodeText) || data.GetDataPresent(DataFormats.Text))
        {
            var text = data.GetData(DataFormats.UnicodeText) as string ?? data.GetData(DataFormats.Text) as string;
            if (!string.IsNullOrWhiteSpace(text))
                // a cut off copy would paste wrongly, so something huge is left out altogether
                return text.Length > MaxText ? null : new ClipEntry { Kind = ClipKind.Text, Text = text, Copied = now };
        }

        var picture = ReadPicture(data);
        return picture == null ? null : new ClipEntry { Kind = ClipKind.Picture, Picture = picture, Fingerprint = Fingerprint(picture), Copied = now };
    }

    static BitmapSource? ReadPicture(IDataObject data)
    {
        // PNG keeps see-through areas properly; the plain Windows bitmap often claims to be fully transparent
        if (data.GetDataPresent("PNG", false) && data.GetData("PNG", false) is MemoryStream png)
        {
            png.Position = 0;
            var frame = BitmapDecoder.Create(png, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            return Keep(frame, PixelFormats.Bgra32);
        }
        if (!data.GetDataPresent(DataFormats.Bitmap)) return null;
        return data.GetData(DataFormats.Bitmap) is BitmapSource bitmap ? Keep(bitmap, PixelFormats.Bgr32) : null;
    }

    /// A private frozen copy.
    static BitmapSource Keep(BitmapSource source, PixelFormat format)
    {
        var copy = new WriteableBitmap(new FormatConvertedBitmap(source, format, null, 0));
        copy.Freeze();
        return copy;
    }

    static string Fingerprint(BitmapSource picture)
    {
        int stride = picture.PixelWidth * 4;
        var pixels = new byte[stride * picture.PixelHeight];
        picture.CopyPixels(pixels, stride, 0);
        return $"{picture.PixelWidth}x{picture.PixelHeight}:{Convert.ToHexString(SHA256.HashData(pixels))}";
    }

    /// The data to put on the clipboard for an entry.
    public static DataObject Write(ClipEntry entry)
    {
        var data = new DataObject();
        switch (entry.Kind)
        {
            case ClipKind.Text:
                data.SetData(DataFormats.UnicodeText, entry.Text);
                break;
            case ClipKind.Files:
                data.SetData(DataFormats.FileDrop, entry.Files);
                break;
            default:
                entry.Compress();
                data.SetImage(entry.Decode());
                data.SetData("PNG", new MemoryStream(entry.Png!), false);
                break;
        }
        data.SetData(OwnMark, new MemoryStream(new byte[] { 1 }), false);
        return data;
    }
}

/// The newest 50 copies within 20 MB. A repeat moves to the top instead of appearing twice.
/// Pinned entries come first and have their own limits: 20 of them, 20 MB. A repeat of one leaves it where it is.
sealed class ClipHistory
{
    public const int Limit = 50, PinLimit = 20;
    public const long Budget = 20 * 1024 * 1024, PinBudget = 20 * 1024 * 1024;

    readonly List<ClipEntry> _entries = new();     // the pinned ones first, newest pin at the top

    public IReadOnlyList<ClipEntry> Entries => _entries;
    public event Action? Changed;
    /// An entry was pinned or unpinned: what is saved is out of date.
    public event Action? PinsChanged;

    int PinCount
    {
        get
        {
            int n = 0;
            while (n < _entries.Count && _entries[n].Pinned) n++;
            return n;
        }
    }

    public IEnumerable<ClipEntry> Find(string query)
    {
        var words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return _entries.Where(e => e.Matches(words));
    }

    public void Add(ClipEntry entry)
    {
        entry.Compress();
        if (_entries.Find(e => e.Pinned && e.SameAs(entry)) is { } pin)
            pin.Copied = entry.Copied;
        else
        {
            _entries.RemoveAll(e => e.SameAs(entry));
            entry.Pinned = false;
            _entries.Insert(PinCount, entry);
            Trim();
        }
        Changed?.Invoke();
    }

    /// Null when done, otherwise why not, in words for the page.
    public string? Pin(ClipEntry entry)
    {
        if (entry.Pinned || !_entries.Contains(entry)) return null;
        int pins = PinCount;
        if (pins >= PinLimit) return $"Only {PinLimit} items can be pinned";
        if (_entries.Take(pins).Sum(e => e.Bytes) + entry.Bytes > PinBudget) return "Pins are full (20 MB)";
        _entries.Remove(entry);
        entry.Pinned = true;
        _entries.Insert(0, entry);
        PinsChanged?.Invoke();
        Changed?.Invoke();
        return null;
    }

    /// Goes to the top of the unpinned ones, so that a slip of the hand does not lose it.
    public void Unpin(ClipEntry entry)
    {
        if (!entry.Pinned || !_entries.Remove(entry)) return;
        entry.Pinned = false;
        _entries.Insert(PinCount, entry);
        Trim();
        PinsChanged?.Invoke();
        Changed?.Invoke();
    }

    /// Puts saved pins back, after any made since the start. The same thing copied meanwhile gives way.
    public void Restore(IReadOnlyList<ClipEntry> pins)
    {
        if (pins.Count == 0) return;
        foreach (var entry in pins)
        {
            if (_entries.Any(e => e.Pinned && e.SameAs(entry))) continue;
            _entries.RemoveAll(e => e.SameAs(entry));
            entry.Pinned = true;
            _entries.Insert(PinCount, entry);
        }
        Changed?.Invoke();
    }

    /// The limits count the unpinned ones only.
    void Trim()
    {
        int first = PinCount;
        if (_entries.Count - first > Limit) _entries.RemoveRange(first + Limit, _entries.Count - first - Limit);
        long total = 0;
        for (int i = first; i < _entries.Count; i++)
        {
            total += _entries[i].Bytes;
            // the oldest go first; the newest copy is always kept
            if (total > Budget && i > first)
            {
                total -= _entries[i].Bytes;
                _entries.RemoveAt(i--);
            }
        }
    }

    /// "Hold to clear": the pins stay.
    public void Clear()
    {
        if (_entries.RemoveAll(e => !e.Pinned) > 0) Changed?.Invoke();
    }

    /// Everything, pins too, from memory. What is saved on disk is not touched.
    public void Forget()
    {
        if (_entries.Count == 0) return;
        _entries.Clear();
        Changed?.Invoke();
    }
}

/// What is saved for one pin.
sealed record SavedPin(ClipKind Kind, DateTime Copied, string? Text, string[]? Files, string? Fingerprint, byte[]? Png);

/// data\pins.dat: the pinned entries and nothing else, encrypted for this Windows account.
/// Not safe for two threads at once: the feature does one thing after another.
sealed class PinFile
{
    public const string Name = "pins.dat";

    readonly string _path;
    readonly Action<string> _log;
    bool _unreadable;       // there is a file that could not be opened: it is left as it is

    public PinFile(string folder, Action<string> log)
    {
        _path = Path.Combine(folder, Name);
        _log = log;
    }

    public List<ClipEntry> Load()
    {
        var none = new List<ClipEntry>();
        if (!File.Exists(_path)) return none;
        byte[] closed;
        try { closed = File.ReadAllBytes(_path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _unreadable = true;
            _log($"Pinned items could not be read, so they are left alone: {ex.GetType().Name}");
            return none;
        }
        try
        {
            var plain = ProtectedData.Unprotect(closed, null, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<List<SavedPin>>(plain)!.Select(ClipEntry.FromSaved).ToList();
        }
        catch (Exception ex)
        {
            // the type only: a message could quote what is inside
            _log($"{Name} is damaged and was set aside ({ex.GetType().Name})");
            try { File.Move(_path, _path + ".bad", true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _unreadable = true; }
            return none;
        }
    }

    /// No pins, no file.
    public void Save(IReadOnlyList<SavedPin> pins)
    {
        if (_unreadable) return;
        try
        {
            if (pins.Count == 0) { Remove(""); Remove(".tmp"); return; }
            var closed = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(pins), null, DataProtectionScope.CurrentUser);
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllBytes(_path + ".tmp", closed);
            File.Move(_path + ".tmp", _path, true);
        }
        catch (Exception ex) { _log($"Pinned items could not be saved: {ex.GetType().Name}"); }
    }

    /// Switched off: nothing of the pins stays on disk.
    public void Delete()
    {
        _unreadable = false;
        foreach (var suffix in new[] { "", ".tmp", ".bad" })
            try { Remove(suffix); }
            catch (Exception ex) { _log($"Saved pins could not be deleted: {ex.GetType().Name}"); }
    }

    void Remove(string suffix)
    {
        if (File.Exists(_path + suffix)) File.Delete(_path + suffix);
    }
}
