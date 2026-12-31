using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ShourZnotch.Core;
using ShourZnotch.Features.Tools;
using Path = System.IO.Path;

namespace ShourZnotch.Features.Screenshots;

public sealed class ScreenshotSettings
{
    /// How long the card waits: 4, 6 or 10 seconds.
    public int Seconds { get; set; } = 6;
    /// Also a PDF or picture saved to the Desktop or Documents folder.
    public bool Exports { get; set; } = true;
}

/// A new screenshot waits in the island for a few seconds, ready to be opened, copied or dragged out.
public sealed class ScreenshotFeature : IslandFeature, IShotActions
{
    public const string Section = "screenshot", AlertKey = "screenshot";
    static readonly int[] Choices = { 4, 6, 10 };

    FeatureContext? _ctx;
    ScreenshotWatcher? _watcher;
    readonly List<ScreenshotWatcher> _exports = new();
    long _latest;               // the Order of the shot on the card; the picture itself is only held by the alert
    bool _missingLogged;

    // test seams: another folder; what was announced; and what would leave ShourZnotch
    internal string? Folder = null;
    internal string[]? ExportFolders = null;
    internal Action<string>? Announced = null;
    internal Action<ProcessStartInfo> Launch = start => Process.Start(start)?.Dispose();
    internal Func<DependencyObject, DataObject, DragDropEffects> Drag = (source, data) => DragDrop.DoDragDrop(source, data, ShelfDrag.Effects);
    internal Action<DataObject> ToClipboard = data => Clipboard.SetDataObject(data, true);
    internal bool Watching => _watcher != null;

    public override string Id => "screenshot";
    public override string Name => "Screenshots";
    public override string Description => "A new screenshot waits in the island for a few seconds, ready to drag into another program.";
    public override int Order => 95;

    public override void Start(FeatureContext context)
    {
        _ctx = context;
        _latest = 0;
        WatchExports(context);
        var folder = Folder ?? ScreenshotWatcher.Folder();
        if (folder == null || !Directory.Exists(folder))
        {
            if (!_missingLogged) context.Log("Screenshots: the Screenshots folder was not found, so nothing is watched");
            _missingLogged = true;
            return;
        }
        ScreenshotWatcher? watcher = null;
        try
        {
            watcher = new ScreenshotWatcher(folder,
                shot => context.Ui(() => { if (watcher == _watcher) Show(context, shot); }),     // not after Stop
                context.Log);
            _watcher = watcher;
        }
        catch (Exception ex) { context.Log($"Screenshots: could not watch the folder ({ex.GetType().Name})"); }
    }

    public override void Stop()
    {
        _watcher?.Dispose(); _watcher = null;
        foreach (var w in _exports) w.Dispose();
        _exports.Clear();
        _ctx?.Activities.Dismiss(AlertKey);
        _ctx = null;
    }

    /// The top of the Desktop and of Documents: where drawings and sheets usually get exported to.
    void WatchExports(FeatureContext context)
    {
        // a test that names its own screenshot folder is not to watch the real Desktop
        var folders = ExportFolders ?? (Folder != null ? [] :
            new[] { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) });
        var settings = context.Settings.Get<ScreenshotSettings>(Section);
        foreach (var folder in folders)
        {
            if (!Directory.Exists(folder)) continue;
            try
            {
                _exports.Add(new ScreenshotWatcher(folder,
                    shot => context.Ui(() => { if (_ctx == context && settings.Exports) Show(context, shot); }),
                    context.Log, exports: true));
            }
            catch (Exception ex) { context.Log($"Screenshots: could not watch an export folder ({ex.GetType().Name})"); }
        }
    }

    void Show(FeatureContext context, Shot shot)
    {
        if (shot.Order < _latest) return;                 // an older file that took longer to finish
        _latest = shot.Order;
        int seconds = context.Settings.Get<ScreenshotSettings>(Section).Seconds;
        context.Activities.Post(Alert(shot, this, TimeSpan.FromSeconds(Choices.Contains(seconds) ? seconds : 6)));
        Announced?.Invoke(shot.Path);
    }

    static IslandAlert Alert(Shot shot, IShotActions? actions, TimeSpan duration) => new()
    {
        Key = AlertKey, Shape = AlertShape.Expanded, Size = new Size(340, 84), Priority = 40, Duration = duration, KeepCircles = true,
        Expanded = () => new ScreenshotView(shot, actions),
        Clicked = actions == null ? null : () => actions.Open(shot),
    };

    // ---------- the card's actions ----------

    /// Puts the card away, unless a newer screenshot has taken it over.
    void Done(Shot shot)
    {
        if (shot.Order == _latest) _ctx?.Activities.Dismiss(AlertKey);
    }

    public void Open(Shot shot) => Run(new ProcessStartInfo(shot.Path) { UseShellExecute = true }, shot);
    public void ShowInFolder(Shot shot) => Run(new ProcessStartInfo("explorer.exe", $"/select,\"{shot.Path}\""), shot);

    void Run(ProcessStartInfo start, Shot shot)
    {
        if (_ctx == null) return;
        ToolsNative.AllowSetForegroundWindow(-1);
        try { Launch(start); }
        catch (Exception ex) { _ctx.Log($"Screenshots: could not open it ({ex.GetType().Name})"); return; }
        Done(shot);
    }

    /// The picture at full size (for chats and documents) and the file (for folders). Not marked as ShourZnotch's own, so
    /// that the clipboard history keeps it.
    public void Copy(Shot shot, Action copied)
    {
        var context = _ctx;
        if (context == null) return;
        if (ScreenshotWatcher.IsPdf(shot.Path))
        {
            var file = new DataObject();
            file.SetData(DataFormats.FileDrop, new[] { shot.Path });
            ToClipboard(file);
            copied();
            return;
        }
        _ = Task.Run(() =>
        {
            try
            {
                var bytes = File.ReadAllBytes(shot.Path);
                var full = ScreenshotWatcher.Decode(new MemoryStream(bytes), 0);
                context.Ui(() =>
                {
                    ToClipboard(CopyData(shot.Path, full, bytes));
                    copied();
                });
            }
            catch (Exception ex) { context.Log($"Screenshots: copy failed ({ex.GetType().Name})"); }
        });
    }

    internal static DataObject CopyData(string path, BitmapSource picture, byte[] file)
    {
        var data = new DataObject();
        data.SetImage(picture);
        // as the clipboard history does: some programs take a PNG more faithfully than the plain Windows bitmap
        if (Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase))
            data.SetData("PNG", new MemoryStream(file), false);
        data.SetData(DataFormats.FileDrop, new[] { path });
        return data;
    }

    /// The card may time out during the drag; the drag carries its own copy of the path and finishes anyway.
    public void DragOut(DependencyObject source, Shot shot)
    {
        var context = _ctx;
        if (context == null || !File.Exists(shot.Path)) return;
        using var hold = context.Island.HoldOpen();
        DragDropEffects result;
        try { result = Drag(source, ShelfDrag.Data(new[] { shot.Path })); }
        catch (Exception ex) { context.Log($"Screenshots: drag failed ({ex.GetType().Name})"); return; }
        if (result != DragDropEffects.None) Done(shot);
    }

    // ---------- settings and pictures ----------

    public override FrameworkElement CreateSettingsView(FeatureContext context)
    {
        var settings = context.Settings.Get<ScreenshotSettings>(Section);
        int at = Array.IndexOf(Choices, settings.Seconds);
        return SettingsUi.Section("Screenshots",
            SettingsUi.Choice("Waits in the island for", Choices.Select(s => $"{s} seconds").ToList(), at < 0 ? 1 : at, i =>
            {
                if (i < 0) return;
                settings.Seconds = Choices[i];
                context.Settings.Save(Section);
            }),
            SettingsUi.Toggle("Also show exports", settings.Exports, v => { settings.Exports = v; context.Settings.Save(Section); },
                "A new PDF or picture on the Desktop or in Documents waits in the island too."),
            new TextBlock
            {
                Text = "Works for screenshots Windows saves as files. A snip that is only copied is not seen.",
                TextWrapping = TextWrapping.Wrap,
            });
    }

    public override IEnumerable<DemoScene> GetDemoScenes()
    {
        var shot = new Shot(@"C:\Samples\Screenshot.png", SamplePicture(), 1);
        yield return new DemoScene
        {
            Name = "screenshot-card", State = IslandState.AlertExpanded, MorphFrom = IslandState.Idle,
            Alert = Alert(shot, null, TimeSpan.FromSeconds(6)),
        };
        yield return new DemoScene
        {
            Name = "export-card", State = IslandState.AlertExpanded, MorphFrom = IslandState.Idle,
            Alert = Alert(new Shot(@"C:\Samples\Sheet 01.png", SamplePicture(), 2, "Export ready"), null, TimeSpan.FromSeconds(6)),
        };
    }

    /// A made-up window on a blue desktop.
    static BitmapSource SamplePicture()
    {
        const int width = 240, height = 150;
        var pixels = new byte[width * height * 4];
        void Fill(int x, int y, int w, int h, Color c)
        {
            for (int row = y; row < y + h; row++)
                for (int column = x; column < x + w; column++)
                {
                    int i = (row * width + column) * 4;
                    pixels[i] = c.B; pixels[i + 1] = c.G; pixels[i + 2] = c.R; pixels[i + 3] = 255;
                }
        }
        Fill(0, 0, width, height, Color.FromRgb(0x3D, 0x6F, 0xC4));
        Fill(28, 18, 184, 112, Color.FromRgb(0xF2, 0xF2, 0xF4));
        Fill(28, 18, 184, 18, Color.FromRgb(0xD5, 0xD7, 0xDC));
        Fill(40, 48, 70, 68, Color.FromRgb(0xE8, 0xA2, 0x6B));
        for (int line = 0; line < 5; line++) Fill(122, 50 + line * 14, line == 4 ? 44 : 76, 6, Color.FromRgb(0x9A, 0x9C, 0xA4));
        Fill(0, 138, width, 12, Color.FromRgb(0x1C, 0x2A, 0x44));
        var picture = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        picture.Freeze();
        return picture;
    }
}
