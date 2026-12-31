using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ShourZnotch.Core;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Path = System.IO.Path;

namespace ShourZnotch.Features.Studio;

public sealed class RenderWatchSettings
{
    public const string Section = "renderwatch";
    public List<string> Folders { get; set; } = new();
    public bool Subfolders { get; set; }
}

sealed record RenderInfo(string FileName, string Details, ImageSource? Preview);

/// Tells you when D5 (or anything else) has finished writing a picture or video into a folder you picked.
public sealed class RenderWatchFeature : IslandFeature
{
    const string AlertKey = "renderwatch-finished";

    FeatureContext? _ctx;
    RenderBatchActivity? _activity;
    Worker? _worker;
    Action<string>? _settingsChanged;
    string _latest = "";

    public override string Id => "renderwatch";
    public override string Name => "Render watch";
    public override string Description => "Tells you when a render has been saved into a folder you choose.";
    public override int Order => 110;

    public override void Start(FeatureContext context)
    {
        _ctx = context;
        _activity = new RenderBatchActivity(() =>
        {
            var folder = Path.GetDirectoryName(_latest);
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return false;
            StudioUi.Launch("explorer.exe", $"\"{folder}\"", context.Log);
            return true;
        });
        context.Activities.Register(_activity);

        DateTime started;
        using (var me = Process.GetCurrentProcess()) started = me.StartTime.ToUniversalTime();
        var worker = new Worker(started, context.Log);
        worker.Ticked += tick => context.Ui(() => { if (ReferenceEquals(_worker, worker)) Apply(tick); });
        _worker = worker;
        Watch();

        _settingsChanged = section => { if (section == RenderWatchSettings.Section) Watch(); };
        context.Settings.Changed += _settingsChanged;
    }

    public override void Stop()
    {
        if (_ctx != null && _settingsChanged != null) _ctx.Settings.Changed -= _settingsChanged;
        _settingsChanged = null;
        _worker?.Dispose();
        _worker = null;
        _ctx?.Activities.Dismiss(AlertKey);
        if (_activity != null) _ctx?.Activities.Unregister(_activity);
        _activity = null;
        _ctx = null;
    }

    void Watch()
    {
        if (_ctx == null || _worker == null) return;
        var s = _ctx.Settings.Get<RenderWatchSettings>(RenderWatchSettings.Section);
        _worker.Watch(s.Folders.ToArray(), s.Subfolders);
    }

    async void Apply(RenderTick tick)
    {
        var context = _ctx;
        if (context == null || _activity == null) return;
        if (tick.Latest != null) _latest = tick.Latest;
        _activity.Show(tick.Running, tick.Latest);
        if (tick.Announce is not { Count: > 0 } files) return;

        try
        {
            var newest = files[^1];
            var describe = Task.Run(() => Describe(newest));
            var info = await Task.WhenAny(describe, Task.Delay(5000)) == describe
                ? await describe
                : new RenderInfo(Path.GetFileName(newest), FolderName(newest), null);
            if (!ReferenceEquals(context, _ctx)) return;    // switched off meanwhile

            var shelf = context.Services.Get<IShelfService>();
            context.Log(files.Count == 1 ? $"Render finished: {info.FileName}" : $"{files.Count} renders finished, last {info.FileName}");
            foreach (var file in files) context.Services.Get<IAwayNews>()?.Add("render", file.ToString()!);
            context.Activities.Post(FinishedAlert(info, files.Count,
                open: () => StudioUi.Launch(newest, "", context.Log),
                showInFolder: () =>
                {
                    StudioUi.Launch("explorer.exe", $"/select,\"{newest}\"", context.Log);
                    context.Activities.Dismiss(AlertKey);
                },
                addToShelf: shelf == null ? null : () =>
                {
                    Log.Try("add renders to shelf", () => context.Services.Get<IShelfService>()?.Add(files));
                    context.Activities.Dismiss(AlertKey);
                }));
        }
        catch (Exception ex) { context.Log($"Render watch: {ex.Message}"); }
    }

    static string FolderName(string file)
    {
        var folder = Path.GetDirectoryName(file) ?? "";
        var name = Path.GetFileName(folder);
        return name.Length > 0 ? name : folder;
    }

    /// Small preview, pixel size and folder. Runs off the UI thread; every part may fail on its own.
    internal static async Task<RenderInfo> Describe(string file)
    {
        ImageSource? preview = null;
        int width = 0, height = 0;
        var extension = Path.GetExtension(file).ToLowerInvariant();
        if (extension is ".png" or ".jpg" or ".jpeg" or ".tif" or ".tiff")
        {
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
                width = frame.PixelWidth; height = frame.PixelHeight;
                stream.Position = 0;
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                if (width > 480) image.DecodePixelWidth = 480;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                preview = image;
            }
            catch { /* unreadable picture: show the placeholder */ }
        }
        else
        {
            try
            {
                var storage = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(file));
                try
                {
                    if (extension is ".mp4" or ".mov")
                    {
                        var video = await storage.Properties.GetVideoPropertiesAsync();
                        width = (int)video.Width; height = (int)video.Height;
                    }
                    else
                    {
                        var picture = await storage.Properties.GetImagePropertiesAsync();
                        width = (int)picture.Width; height = (int)picture.Height;
                    }
                }
                catch { /* no size then */ }

                using var thumbnail = await storage.GetThumbnailAsync(ThumbnailMode.SingleItem, 480);
                if (thumbnail != null && thumbnail.Type == ThumbnailType.Image)
                {
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.StreamSource = thumbnail.AsStreamForRead();
                    image.EndInit();
                    image.Freeze();
                    preview = image;
                }
            }
            catch { /* Windows has no preview for this file */ }
        }
        var details = width > 0 && height > 0 ? $"{width} \u00D7 {height}, {FolderName(file)}" : FolderName(file);
        return new RenderInfo(Path.GetFileName(file), details, preview);
    }

    static IslandAlert FinishedAlert(RenderInfo info, int count, Action open, Action showInFolder, Action? addToShelf) => new()
    {
        Key = AlertKey,
        Shape = AlertShape.Expanded,
        Size = new Size(371, 136),
        Duration = TimeSpan.FromSeconds(6),
        Priority = 50,
        Celebrate = true,
        Tint = Theme.Teal,
        Clicked = open,
        Expanded = () =>
        {
            var root = new StackPanel { Margin = new Thickness(20, 14, 20, 0) };

            var top = new DockPanel { Height = 63 };
            var picture = new Border { Width = 112, Height = 63, CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 0, 12, 0) };
            if (info.Preview != null) picture.Background = new ImageBrush(info.Preview) { Stretch = Stretch.UniformToFill };
            else
            {
                picture.Background = Theme.Fill;
                picture.Child = Theme.Icon("\uE91B", 22, Theme.Secondary);
            }
            top.Children.Add(picture);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(Theme.Text(count == 1 ? "Render finished" : $"{count} renders finished", 15, FontWeights.SemiBold));
            text.Children.Add(Theme.Text(info.FileName, 13, FontWeights.Normal));
            text.Children.Add(StudioUi.Secondary(info.Details));
            top.Children.Add(text);
            root.Children.Add(top.In(0));

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 7, 0, 0) };
            buttons.Children.Add(Theme.TextButton("Show in folder", showInFolder));
            if (addToShelf != null)
            {
                var add = Theme.TextButton("Add to shelf", addToShelf);
                add.Margin = new Thickness(8, 0, 0, 0);
                buttons.Children.Add(add);
            }
            root.Children.Add(buttons.In(1));
            return root;
        },
    };

    public override FrameworkElement CreateSettingsView(FeatureContext context)
    {
        var s = context.Settings.Get<RenderWatchSettings>(RenderWatchSettings.Section);
        var list = new StackPanel();
        void Save() => context.Settings.Save(RenderWatchSettings.Section);
        void Fill()
        {
            list.Children.Clear();
            if (s.Folders.Count == 0)
                list.Children.Add(new TextBlock { Text = "No folders yet, so nothing is being watched.", Opacity = 0.75, Margin = new Thickness(0, 0, 0, 8) });
            foreach (var folder in s.Folders.ToArray())
            {
                var remove = new Button { Content = "Remove", Margin = new Thickness(12, 0, 0, 0), Padding = new Thickness(10, 2, 10, 2) };
                remove.Click += (_, _) => { s.Folders.Remove(folder); Save(); Fill(); };
                list.Children.Add(SettingsUi.Row(folder, remove, Directory.Exists(folder) ? null : "This folder cannot be found right now."));
            }
        }
        Fill();

        var add = new Button { Content = "Add folder", HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 6, 0, 8) };
        add.Click += (_, _) => Log.Try("choose render folder", () =>
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose the folder your renders are saved in", Multiselect = true };
            if (dialog.ShowDialog() != true) return;
            foreach (var folder in dialog.FolderNames)
                if (!s.Folders.Contains(folder, StringComparer.OrdinalIgnoreCase)) s.Folders.Add(folder);
            Save();
            Fill();
        });

        return SettingsUi.Section("Folders to watch",
            list,
            add,
            SettingsUi.Toggle("Also watch folders inside them", s.Subfolders, v => { s.Subfolders = v; Save(); }),
            new TextBlock
            {
                Text = "Pictures (PNG, JPG, TIFF, EXR) and videos (MP4, MOV) are reported once they are completely saved. ShourZnotch cannot see D5's own progress, only finished files.",
                TextWrapping = TextWrapping.Wrap, Opacity = 0.75, Margin = new Thickness(0, 8, 0, 0),
            });
    }

    public override IEnumerable<DemoScene> GetDemoScenes()
    {
        var sky = new LinearGradientBrush(Color.FromRgb(0x8E, 0xC5, 0xFF), Color.FromRgb(0xF6, 0xE7, 0xC9), 90);
        sky.Freeze();
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open())
        {
            dc.DrawRectangle(sky, null, new Rect(0, 0, 160, 90));
            dc.DrawRectangle(Theme.Freeze(Color.FromRgb(0xF4, 0xF1, 0xEA)), null, new Rect(28, 34, 104, 40));
            for (int i = 0; i < 6; i++) dc.DrawRectangle(Theme.Freeze(Color.FromRgb(0x3E, 0x5C, 0x76)), null, new Rect(35 + i * 16, 42, 9, 12));
            dc.DrawRectangle(Theme.Freeze(Color.FromRgb(0x6B, 0x8F, 0x5A)), null, new Rect(0, 74, 160, 16));
        }
        drawing.Freeze();
        var preview = new DrawingImage(drawing);
        preview.Freeze();

        yield return new DemoScene
        {
            Name = "render-alert", State = IslandState.AlertExpanded, MorphFrom = IslandState.Idle,
            Alert = FinishedAlert(new RenderInfo("Library_entrance_view_03.png", "3840 \u00D7 2160, Renders", preview), 1, () => { }, () => { }, () => { }),
        };
        yield return new DemoScene
        {
            Name = "render-alert-many", State = IslandState.AlertExpanded,
            Alert = FinishedAlert(new RenderInfo("Ward_corridor_night_with_a_very_long_file_name_012.exr", "Night set", null), 6, () => { }, () => { }, null),
        };
        RenderBatchActivity Batch()
        {
            var a = new RenderBatchActivity(() => false);
            a.Show(6, @"C:\Renders\Library_entrance_view_06.png");
            return a;
        }
        yield return new DemoScene { Name = "render-batch-compact", State = IslandState.Compact, Attached = Batch() };
        yield return new DemoScene { Name = "render-batch-expanded", State = IslandState.Expanded, Attached = Batch(), MorphFrom = IslandState.Compact };
    }

    /// The folder watchers and one loop that asks the batcher every half second while there is something to follow.
    sealed class Worker : IDisposable
    {
        readonly ConcurrentQueue<string> _seen = new();
        readonly SemaphoreSlim _signal = new(0);
        readonly CancellationTokenSource _stop = new();
        readonly List<FileSystemWatcher> _watchers = new();
        readonly RenderBatcher _batcher;
        readonly Action<string> _log;
        long _lastEventTicks = DateTime.UtcNow.Ticks;

        public event Action<RenderTick>? Ticked;

        public Worker(DateTime startedUtc, Action<string> log)
        {
            _batcher = new RenderBatcher(startedUtc);
            _log = log;
            _ = Task.Run(Loop);
        }

        public void Watch(IReadOnlyList<string> folders, bool subfolders)
        {
            foreach (var w in _watchers) w.Dispose();
            _watchers.Clear();
            foreach (var folder in folders)
            {
                try
                {
                    if (!Directory.Exists(folder)) { _log($"Render watch: folder not found: {folder}"); continue; }
                    var w = new FileSystemWatcher(folder)
                    {
                        IncludeSubdirectories = subfolders,
                        InternalBufferSize = 64 * 1024,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite,
                    };
                    w.Created += (_, e) => Add(e.FullPath);
                    w.Changed += (_, e) => Add(e.FullPath);
                    w.Renamed += (_, e) => Add(e.FullPath);
                    w.Error += (_, e) => Rescan(folder, subfolders, e.GetException());
                    w.EnableRaisingEvents = true;
                    _watchers.Add(w);
                }
                catch (Exception ex) { _log($"Render watch: cannot watch {folder}: {ex.Message}"); }
            }
        }

        void Add(string path)
        {
            Interlocked.Exchange(ref _lastEventTicks, DateTime.UtcNow.Ticks);
            if (!RenderBatcher.Wanted(path)) return;
            _seen.Enqueue(path);
            _signal.Release();
        }

        /// The watcher lost events: look once for files newer than the last one we heard about.
        void Rescan(string folder, bool subfolders, Exception error)
        {
            _log($"Render watch: {error.Message} Looking through {folder} again.");
            var since = new DateTime(Interlocked.Read(ref _lastEventTicks), DateTimeKind.Utc).AddSeconds(-5);
            try
            {
                var options = new EnumerationOptions { RecurseSubdirectories = subfolders, IgnoreInaccessible = true };
                foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", options))
                    if (file.LastWriteTimeUtc >= since || file.CreationTimeUtc >= since) Add(file.FullName);
            }
            catch (Exception ex) { _log($"Render watch: {ex.Message}"); }
        }

        static FileFacts? Facts(string path)
        {
            try
            {
                var f = new FileInfo(path);
                return f.Exists ? new FileFacts(f.Length, f.LastWriteTimeUtc, f.CreationTimeUtc) : null;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        static bool CanOpen(string path)
        {
            try
            {
                // fails while any program still has the file open for writing
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        async Task Loop()
        {
            var token = _stop.Token;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    // sleep until something happens; while following files look every half second
                    if (_batcher.Idle) await _signal.WaitAsync(token);
                    else await Task.Delay(500, token);
                    while (_signal.CurrentCount > 0 && _signal.Wait(0)) { }
                    var now = DateTime.UtcNow;
                    while (_seen.TryDequeue(out var path)) _batcher.Seen(path, now);
                    try { Ticked?.Invoke(_batcher.Tick(now, Facts, CanOpen)); }
                    catch (Exception ex) { _log($"Render watch: {ex.Message}"); }
                }
            }
            catch (OperationCanceledException) { }
        }

        public void Dispose()
        {
            foreach (var w in _watchers) w.Dispose();
            _watchers.Clear();
            _stop.Cancel();
        }
    }
}

sealed class RenderBatchActivity(Func<bool> openFolder) : LiveActivity("renderwatch", "Rendering batch", 45)
{
    int _count;
    string _latest = "";
    readonly List<Action> _views = new();

    public override Size ExpandedSize => new(371, 84);
    public override bool Open() => openFolder();

    /// count 0 = no batch running.
    public void Show(int count, string? latest)
    {
        if (count <= 0) { IsActive = false; return; }
        _count = count;
        _latest = latest == null ? "" : Path.GetFileName(latest);
        Tint = Theme.Teal;
        foreach (var update in _views) update();
        IsActive = true;
    }

    void Bind(Action update) { _views.Add(update); update(); }

    public override FrameworkElement CreateView(ViewSlot slot)
    {
        if (slot is ViewSlot.Leading or ViewSlot.Minimal) return Theme.Icon("\uE8B9", 16, StudioUi.Teal);
        if (slot == ViewSlot.Trailing)
        {
            var count = Theme.Number("", 14, FontWeights.SemiBold, StudioUi.Teal);
            Bind(() => count.Text = _count.ToString());
            return count;
        }
        var title = "";
        var subtitle = "";
        var view = StudioUi.IconRow("\uE8B9", StudioUi.Teal, title, subtitle);
        var lines = (StackPanel)((Grid)view).Children[1];
        Bind(() =>
        {
            ((TextBlock)lines.Children[0]).Text = _count == 1 ? "1 render so far" : $"{_count} renders so far";
            ((TextBlock)lines.Children[1]).Text = _latest;
        });
        return view;
    }
}
