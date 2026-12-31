using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ShourZnotch.Core;

namespace ShourZnotch.Features.Tools;

public sealed class ClipboardSettings
{
    public bool PasteStraightAway { get; set; } = true;
    public bool KeepPins { get; set; } = true;
}

public sealed class ClipboardFeature : IslandFeature
{
    const int WM_CLIPBOARDUPDATE = 0x031D;
    /// How long Stop waits for the pin file. 20 MB of pins takes a second or two to encrypt.
    internal const int FileWait = 10_000;

    readonly ClipHistory _history = new();      // same object for the life of the feature: built pages stay right
    FeatureContext? _context;
    DispatcherTimer? _read, _paste;
    IDisposable? _hook;
    int _attempt;
    bool _listening;
    // pins on disk: reading, saving and deleting happen one after another, off the drawing thread
    Task _files = Task.CompletedTask;
    PinFile? _pins;
    bool _restored;         // until the saved pins are back, saving would write over them
    bool _saveLater;
    int _saves;             // only the newest of several waiting saves is worth writing

    /// Done when everything asked of the pin file so far has been done. For the tests.
    internal Task Files => _files;
    internal bool Restored => _restored;
    internal ClipHistory History => _history;

    public override string Id => "clipboard";
    public override string Name => "Clipboard history";
    public override string Description => "Keeps the last things you copied, ready to paste again.";
    public override int Order => 20;

    public override void Start(FeatureContext context)
    {
        _context = context;
        _read = new DispatcherTimer(DispatcherPriority.Normal);
        _read.Tick += (_, _) => ReadNow();
        _paste = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(120) };
        _paste.Tick += (_, _) => { _paste!.Stop(); SendPaste(); };
        _hook = context.Island.AddMessageHook((message, _, _) =>
        {
            if (message != WM_CLIPBOARDUPDATE || _read == null) return;
            _attempt = 0;
            _read.Stop();
            _read.Interval = TimeSpan.FromMilliseconds(80);     // the program copying may still be writing
            _read.Start();
        });
        _listening = ToolsNative.AddClipboardFormatListener(context.Island.Hwnd);
        if (!_listening) context.Log("Clipboard history could not watch the clipboard");

        var file = _pins = new PinFile(context.Settings.DataDirectory, context.Log);
        _history.PinsChanged += SavePins;
        _saveLater = false;
        _restored = !Settings.KeepPins;
        if (_restored) Queue(file.Delete);
        else
            Queue(() =>
            {
                var saved = file.Load();
                context.Ui(() =>
                {
                    if (!ReferenceEquals(file, _pins)) return;      // stopped meanwhile
                    _history.Restore(saved);
                    _restored = true;
                    if (_saveLater) SavePins();
                });
            });
    }

    public override void Stop()
    {
        if (_listening && _context != null) ToolsNative.RemoveClipboardFormatListener(_context.Island.Hwnd);
        _listening = false;
        _hook?.Dispose(); _hook = null;
        _read?.Stop(); _read = null;
        _paste?.Stop(); _paste = null;
        _history.PinsChanged -= SavePins;
        Task.WaitAny(new[] { _files }, FileWait);   // a pin made just now must be on disk before the program goes
        _pins = null;
        _history.Forget();
        _context = null;
    }

    void Queue(Action work) => _files = _files.ContinueWith(_ => work(), TaskScheduler.Default);

    void SavePins()
    {
        if (_pins is not { } file || !Settings.KeepPins) return;
        if (!_restored) { _saveLater = true; return; }
        var pins = _history.Entries.Where(e => e.Pinned).Select(e => e.ToSaved()).ToList();
        int mine = Interlocked.Increment(ref _saves);
        Queue(() => { if (mine == Volatile.Read(ref _saves)) file.Save(pins); });
    }

    /// The switch in Settings. Also works while the feature is off.
    internal void SetKeepPins(FeatureContext context, bool keep)
    {
        context.Settings.Get<ClipboardSettings>("clipboard").KeepPins = keep;
        context.Settings.Save("clipboard");
        if (keep) SavePins();
        else Queue((_pins ?? new PinFile(context.Settings.DataDirectory, context.Log)).Delete);
    }

    void ReadNow()
    {
        _read?.Stop();
        try
        {
            var data = Clipboard.GetDataObject();
            if (data != null) Ingest(data);
        }
        catch (ExternalException) when (_attempt < 5)       // somebody else has the clipboard open
        {
            _attempt++;
            if (_read == null) return;
            _read.Interval = TimeSpan.FromMilliseconds(40);
            _read.Start();
        }
        catch (Exception ex)
        {
            _context?.Log($"A copy could not be read: {ex.GetType().Name}");     // the type only, never content
        }
    }

    void Ingest(IDataObject data)
    {
        if (ClipboardReader.Read(data, DateTime.Now) is not { } entry) return;
        if (entry.Kind != ClipKind.Picture || _context == null) { _history.Add(entry); return; }
        // compressing a large picture takes a moment: not on the thread that draws the island
        var context = _context;
        _ = Task.Run(() =>
        {
            try { entry.Compress(); }
            catch (Exception ex) { context.Log($"A copied picture could not be kept: {ex.GetType().Name}"); return; }
            context.Ui(() => { if (ReferenceEquals(context, _context)) _history.Add(entry); });
        });
    }

    void Use(ClipEntry entry)
    {
        if (_context == null) return;
        try { Clipboard.SetDataObject(ClipboardReader.Write(entry), true); }
        catch (Exception ex) { _context.Log($"Could not put an entry back on the clipboard: {ex.GetType().Name}"); return; }
        entry.Copied = DateTime.Now;
        _history.Add(entry);
        _context.Island.Collapse();     // also hands the keyboard back if the island had it
        if (Settings.PasteStraightAway) _paste?.Start();
    }

    void SendPaste()
    {
        if (ToolsNative.OwnWindowInFront()) return;
        var keys = ToolsNative.CtrlV();
        if (ToolsNative.SendInput((uint)keys.Length, keys, Marshal.SizeOf<ToolsNative.Input>()) != keys.Length)
            _context?.Log("Windows did not accept the paste keys");
    }

    ClipboardSettings Settings => _context?.Settings.Get<ClipboardSettings>("clipboard") ?? new ClipboardSettings();

    public override IEnumerable<PanelPage> GetPages()
    {
        yield return Page(() => new ClipboardPage(_history, Use));
    }

    static PanelPage Page(Func<FrameworkElement> create) => new()
    {
        Id = "clipboard", Title = "Clipboard", Glyph = "\uE77F", Order = 20, Height = 260, Create = create,
    };

    public override FrameworkElement CreateSettingsView(FeatureContext context)
    {
        var s = context.Settings.Get<ClipboardSettings>("clipboard");
        return SettingsUi.Section("Clipboard",
            SettingsUi.Toggle("Paste straight away", s.PasteStraightAway,
                v => { s.PasteStraightAway = v; context.Settings.Save("clipboard"); },
                "Clicking an entry types Ctrl+V into the program you were using. Programs run as administrator do not receive it."),
            SettingsUi.Toggle("Keep pinned items after a restart", s.KeepPins, v => SetKeepPins(context, v)),
            new TextBlock
            {
                Text = "History is kept in memory only and is cleared when ShourZnotch closes. The one exception is what you pin: "
                     + "while the switch above is on, pinned items are saved in ShourZnotch's data folder, encrypted so that only "
                     + "your Windows account can read them. Switching it off deletes that file. You can pin up to 20 items "
                     + "(20 MB), and \"Hold to clear\" leaves them. Copies that password managers mark as private are never kept.",
                TextWrapping = TextWrapping.Wrap, Opacity = 0.75, Margin = new Thickness(0, 8, 0, 0),
            });
    }

    public override IEnumerable<DemoScene> GetDemoScenes()
    {
        yield return new DemoScene { Name = "clipboard-page", State = IslandState.Panel, Page = Page(() => new ClipboardPage(Sample(), _ => { })) };
        yield return new DemoScene { Name = "clipboard-empty", State = IslandState.Panel, Page = Page(() => new ClipboardPage(new ClipHistory(), _ => { })) };
    }

    static ClipHistory Sample()
    {
        var history = new ClipHistory();
        var now = DateTime.Now;
        var pixels = new byte[64 * 48 * 4];
        for (int y = 0; y < 48; y++)
            for (int x = 0; x < 64; x++)
            {
                int i = (y * 64 + x) * 4;
                pixels[i] = (byte)(230 - y * 3); pixels[i + 1] = (byte)(120 + x); pixels[i + 2] = (byte)(80 + y * 3); pixels[i + 3] = 255;
            }
        var picture = BitmapSource.Create(64, 48, 96, 96, PixelFormats.Bgra32, null, pixels, 64 * 4);
        picture.Freeze();
        var pinned = new ClipEntry { Kind = ClipKind.Text, Text = "A1 sheet, 1:200, north arrow top right", Copied = now.AddHours(-3) };
        history.Add(pinned);
        history.Add(new ClipEntry { Kind = ClipKind.Files, Files = new[] { @"C:\Samples\Atrium view 03.png", @"C:\Samples\Section A-A.pdf" }, Copied = now.AddMinutes(-42) });
        history.Add(new ClipEntry { Kind = ClipKind.Picture, Picture = picture, Fingerprint = "sample", Copied = now.AddMinutes(-7) });
        history.Add(new ClipEntry
        {
            Kind = ClipKind.Text, Copied = now,
            Text = "The library's reading wing wraps a planted courtyard so that every waiting area gets daylight\nand a view, and the long corridor is broken into three short ones.",
        });
        history.Pin(pinned);
        return history;
    }
}

/// The list of remembered copies; a click puts one back.
sealed class ClipboardPage : Grid
{
    readonly ClipHistory _history;
    readonly Action<ClipEntry> _use;
    readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 0, 14) };
    readonly Button _clear;
    readonly TextBlock _empty = ToolsUi.Centred("Nothing copied yet", 13);
    readonly TextBlock _notice = Theme.Text("", 12, FontWeights.Medium, ToolsUi.OrangeBrush);     // why a pin was refused
    readonly DispatcherTimer _noticeGone = new() { Interval = TimeSpan.FromSeconds(3) };
    readonly TextBox _search;
    readonly ScrollViewer _scroll;

    public ClipboardPage(ClipHistory history, Action<ClipEntry> use)
    {
        _history = history;
        _use = use;
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) });
        RowDefinitions.Add(new RowDefinition());

        var header = new DockPanel { Margin = new Thickness(8, 0, 8, 6) };
        _clear = new HoldChip("Hold to clear", () => _history.Clear()).Button;
        _clear.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(_clear, Dock.Right);
        header.Children.Add(_clear);
        DockPanel.SetDock(_notice, Dock.Right);
        _notice.Margin = new Thickness(8, 0, 0, 0);
        _notice.Visibility = Visibility.Collapsed;
        header.Children.Add(_notice);
        var (view, box) = ToolsUi.Input("Search", 28);
        // the box covers the rounded ends too: a click there must count as a click into the box, which takes the keyboard
        box.Margin = new Thickness(-14, 0, -14, 0);
        box.Padding = new Thickness(14, 0, 14, 0);
        _search = box;
        header.Children.Add(view);
        Children.Add(header);

        _scroll = ToolsUi.Scroll(_list);
        SetRow(_scroll, 1);
        Children.Add(_scroll);
        _empty.Margin = new Thickness(0, 0, 0, 14);
        SetRow(_empty, 1);
        Children.Add(_empty);

        _search.TextChanged += (_, _) => { Rebuild(); _scroll.ScrollToTop(); };
        _search.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (_history.Find(_search.Text).FirstOrDefault() is { } first) _use(first);
        };
        _noticeGone.Tick += (_, _) => Say(null);

        ToolsUi.WhileShown(this,
            () => { _history.Changed += Rebuild; _search.Clear(); Say(null); Rebuild(); },
            () => { _history.Changed -= Rebuild; Say(null); });
        Arrive.On(this, () => _list.Children.OfType<FrameworkElement>());     // after the list is built
        Rebuild();
    }

    void Say(string? why)
    {
        _noticeGone.Stop();
        _notice.Text = why ?? "";
        _notice.Visibility = why == null ? Visibility.Collapsed : Visibility.Visible;
        if (why != null) _noticeGone.Start();
    }

    void Rebuild()
    {
        _list.Children.Clear();
        var now = DateTime.Now;
        foreach (var entry in _history.Find(_search.Text)) _list.Children.Add(Row(entry, now));
        _empty.Text = _history.Entries.Count == 0 ? "Nothing copied yet" : "Nothing found";
        _empty.Visibility = _list.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _clear.Visibility = _search.Text.Length == 0 && _history.Entries.Any(e => !e.Pinned) ? Visibility.Visible : Visibility.Collapsed;
    }

    FrameworkElement Row(ClipEntry entry, DateTime now)
    {
        var row = new Grid { Margin = new Thickness(8, 0, 8, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (entry.Thumbnail != null)        // only a picture gets a little view of itself
            row.Children.Add(new Border
            {
                Width = 40, Height = 30, CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 0, 12, 0),
                Background = new ImageBrush(entry.Thumbnail) { Stretch = Stretch.UniformToFill },
            });

        var text = Theme.Text(Preview(entry), 13, FontWeights.Normal);
        SetColumn(text, 1);
        row.Children.Add(text);

        var ago = Theme.Text(ToolsUi.Ago(entry.Copied, now), 11.5, FontWeights.Medium, Theme.Secondary);
        ago.Margin = new Thickness(12, 0, 0, 0);
        SetColumn(ago, 2);
        row.Children.Add(ago);

        var button = ToolsUi.Flat(row, () => _use(entry), "Paste " + entry.Kind.ToString().ToLowerInvariant(), 12);
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Height = 36;
        button.Margin = new Thickness(0, 0, 0, 2);

        // beside the row's button, not inside it: pressing the pin must not paste
        var name = entry.Pinned ? "Unpin" : "Pin";
        var pin = ToolsUi.Flat(Theme.Icon(entry.Pinned ? "\uE841" : "\uE718", 13, entry.Pinned ? ToolsUi.BlueBrush : Theme.Secondary), () =>
        {
            if (entry.Pinned) { _history.Unpin(entry); Say(null); }
            else Say(_history.Pin(entry));
        }, name);
        pin.ToolTip = name;
        pin.Width = 32;
        pin.Height = 36;
        pin.Margin = new Thickness(2, 0, 6, 2);

        var line = new DockPanel();
        DockPanel.SetDock(pin, Dock.Right);
        line.Children.Add(pin);
        line.Children.Add(button);
        return line;
    }

    static string Preview(ClipEntry entry)
    {
        switch (entry.Kind)
        {
            case ClipKind.Picture:
                return $"Picture, {entry.Width} x {entry.Height}";
            case ClipKind.Files:
                var first = Path.GetFileName(entry.Files[0].TrimEnd('\\'));
                return entry.Files.Length == 1 ? first : $"{first} and {entry.Files.Length - 1} more";
            default:
                var text = entry.Text.Length > 300 ? entry.Text[..300] : entry.Text;
                return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        }
    }
}
