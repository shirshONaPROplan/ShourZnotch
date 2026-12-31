using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ShourZnotch.Core;
using ShourZnotch.Features.Tools;
using Path = System.IO.Path;

namespace ShourZnotch.Features.Downloads;

/// The left circle: an arrow for what has arrived in Downloads, with the latest files one hover away - those downloads
/// and the files opened anywhere, as File Explorer's Home lists them.
public sealed class DownloadsFeature : IslandFeature, IDownloadActions
{
    public static readonly TimeSpan AlertEvery = TimeSpan.FromSeconds(3);

    FeatureContext? _ctx;
    DownloadList _list = new();
    DownloadsWatcher? _watcher;
    RecentFiles? _recent;
    IReadOnlyList<DownloadItem> _opened = Array.Empty<DownloadItem>();
    DownloadsActivity? _activity;
    DispatcherTimer? _poll;
    readonly List<DownloadItem> _unannounced = new();
    DateTime _announcedAt = DateTime.MinValue;
    string _folder = "";

    // test seam: another folder; and what was announced
    internal string? Folder = null;
    internal readonly List<string> Announced = new();
    internal DownloadList List => _list;
    // test seam: another recent list, and the folder that says it has changed. Another Downloads folder alone reads none.
    internal Func<List<DownloadItem>>? ReadRecent;
    internal string RecentFolder = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
    internal IReadOnlyList<DownloadItem> Shown => ForProgram(RecentFiles.Merge(_list.Recent, _opened), _ctx?.Foreground.ProcessName ?? "");

    /// In InDesign, sheets and pictures come up; in Revit, models and drawings. The newest file stays first, and
    /// everywhere else the list is as File Explorer has it.
    public static IReadOnlyList<DownloadItem> ForProgram(IReadOnlyList<DownloadItem> items, string program)
    {
        string[]? wanted = program.ToLowerInvariant() switch
        {
            "indesign" => new[] { ".pdf", ".jpg", ".jpeg", ".png", ".tif", ".tiff", ".indd" },
            "revit" => new[] { ".rvt", ".rfa", ".dwg" },
            _ => null,
        };
        if (wanted == null || items.Count < 3) return items;
        return items.Take(1).Concat(items.Skip(1).OrderBy(i => wanted.Contains(Path.GetExtension(i.Path), StringComparer.OrdinalIgnoreCase) ? 0 : 1)).ToList();
    }

    public override string Id => "downloads";
    public override string Name => "Downloads";
    public override string Description => "A circle for new files in your Downloads folder, with your latest downloads and opened files one hover away.";
    public override int Order => 90;

    public override void Start(FeatureContext context)
    {
        _ctx = context;
        _list = new DownloadList();
        _opened = Array.Empty<DownloadItem>();
        _activity = new DownloadsActivity(() => Shown, this, OpenFolder, () => _recent?.Again());
        context.Activities.Register(_activity);
        if ((ReadRecent ?? (Folder == null ? RecentFiles.Read : null)) is { } read)
            _recent = new RecentFiles(RecentFolder, read, files => context.Ui(() => Opened(context, files)), context.Log);
        _poll = new DispatcherTimer(DispatcherPriority.Normal, context.Dispatcher) { Interval = TimeSpan.FromMilliseconds(500) };
        _poll.Tick += (_, _) => Log.Try("downloads", () => Poll(DateTime.Now));
        _poll.Stop();

        _folder = Folder ?? DownloadsWatcher.Folder() ?? "";
        if (!Directory.Exists(_folder)) return;
        try
        {
            _watcher = new DownloadsWatcher(_folder,
                path => context.Ui(() => Touched(context, path)),
                path => context.Ui(() => Removed(context, path)),
                () => context.Ui(() => Rescan(context)));
        }
        catch (Exception ex) { context.Log($"Downloads: {ex.Message}"); return; }
        var folder = _folder;
        _ = Task.Run(() =>
        {
            var newest = DownloadsWatcher.Newest(folder);
            context.Ui(() =>
            {
                if (!ReferenceEquals(context, _ctx)) return;
                _list.Seed(newest);
                _activity?.Refresh();
            });
        });
    }

    public override void Stop()
    {
        _watcher?.Dispose(); _watcher = null;
        _recent?.Dispose(); _recent = null;
        _opened = Array.Empty<DownloadItem>();
        _poll?.Stop(); _poll = null;
        if (_activity != null) _ctx?.Activities.Unregister(_activity);
        _activity = null;
        _unannounced.Clear();
        _ctx = null;
    }

    void Touched(FeatureContext context, string path)
    {
        if (!ReferenceEquals(context, _ctx) || DownloadList.Ignored(path) || Directory.Exists(path)) return;
        _list.Touched(path, DateTime.Now);
        if (_list.Waiting) _poll?.Start();
    }

    void Removed(FeatureContext context, string path)
    {
        if (!ReferenceEquals(context, _ctx)) return;
        _unannounced.RemoveAll(i => i.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
        bool was = _opened.Any(o => o.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (was) _opened = _opened.Where(o => !o.Path.Equals(path, StringComparison.OrdinalIgnoreCase)).ToList();
        if (_list.Removed(path) || was) _activity?.Refresh();
    }

    void Opened(FeatureContext context, List<DownloadItem> files)
    {
        if (!ReferenceEquals(context, _ctx) || files.SequenceEqual(_opened)) return;
        _opened = files;
        _activity?.Refresh();
    }

    /// Windows dropped events (a great many at once): look at the newest files again.
    void Rescan(FeatureContext context)
    {
        if (!ReferenceEquals(context, _ctx)) return;
        var folder = _folder;
        _ = Task.Run(() =>
        {
            var newest = DownloadsWatcher.Newest(folder);
            context.Ui(() =>
            {
                if (!ReferenceEquals(context, _ctx)) return;
                var known = new HashSet<string>(_list.Recent.Select(r => r.Path), StringComparer.OrdinalIgnoreCase);
                foreach (var item in newest)
                    if (!known.Contains(item.Path)) Touched(context, item.Path);
            });
        });
    }

    void Poll(DateTime now)
    {
        if (_ctx == null || _activity == null) return;
        var finished = _list.Poll(now, DownloadsWatcher.Probe);
        if (finished.Count > 0)
        {
            _unannounced.AddRange(finished);
            foreach (var item in finished) _ctx.Services.Get<IAwayNews>()?.Add("download", item.Path);
            _activity.Arrived(finished.Count);
        }
        if (_unannounced.Count > 0 && now - _announcedAt >= AlertEvery)
        {
            _announcedAt = now;
            var items = _unannounced.ToList();
            _unannounced.Clear();
            Announced.Add(items.Count == 1 ? items[0].Name : $"{items.Count} new files");
        }
        if (!_list.Waiting && _unannounced.Count == 0) _poll?.Stop();
    }

    // ---------- the list's actions ----------

    public bool CanShelve => _ctx?.Services.Get<IShelfService>() != null;

    public void Open(DownloadItem item) => Start(new ProcessStartInfo(item.Path) { UseShellExecute = true }, item.Name);
    public void ShowInFolder(DownloadItem item) => Start(new ProcessStartInfo("explorer.exe", $"/select,\"{item.Path}\""), item.Name);
    bool OpenFolder() => Start(new ProcessStartInfo("explorer.exe", $"\"{_folder}\""), "the Downloads folder");

    bool Start(ProcessStartInfo start, string what)
    {
        if (_ctx == null) return false;
        ToolsNative.AllowSetForegroundWindow(-1);
        try { Process.Start(start)?.Dispose(); }
        catch (Exception ex) { _ctx.Log($"Could not open {what}: {ex.Message}"); return false; }
        _ctx.Island.Collapse();
        return true;
    }

    public void AddToShelf(DownloadItem item)
    {
        _ctx?.Services.Get<IShelfService>()?.Add(new[] { item.Path });
    }

    public void CopyPath(DownloadItem item)
    {
        try { Clipboard.SetText(item.Path); }
        catch (Exception ex) { _ctx?.Log($"Copy path failed: {ex.GetType().Name}"); }
    }

    public void DragOut(DependencyObject source, DownloadItem item)
    {
        if (!File.Exists(item.Path)) return;
        using var hold = _ctx?.Island.HoldOpen();
        try { DragDrop.DoDragDrop(source, ShelfDrag.Data(new[] { item.Path }), ShelfDrag.Effects); }
        catch (Exception ex) { _ctx?.Log($"Drag out failed: {ex.Message}"); }
    }

    // ---------- pictures ----------

    public override IEnumerable<DemoScene> GetDemoScenes()
    {
        var now = DateTime.Now;
        var sample = new List<DownloadItem>
        {
            new(@"C:\Samples\Site survey.dwg", 4_820_000, now.AddMinutes(-1)),
            new(@"C:\Samples\Atrium_render_final_v3.png", 12_400_000, now.AddMinutes(-9)),
            new(@"C:\Samples\Accessibility code chapter 7 with a very long file name indeed.pdf", 2_100_000, now.AddHours(-2)),
            new(@"C:\Samples\Furniture families.zip", 1_480_000_000, now.AddDays(-1)),
            new(@"C:\Samples\Invoice.pdf", 84_000, now.AddDays(-3)),
        };
        DownloadsActivity Make(int unseen)
        {
            var a = new DownloadsActivity(() => sample, null, () => false);
            a.Arrived(unseen);
            return a;
        }
        yield return new DemoScene { Name = "downloads-circle-idle", State = IslandState.Idle, Left = Make(2) };
        yield return new DemoScene { Name = "downloads-circle-seen", State = IslandState.Idle, Left = Make(0) };
        yield return new DemoScene { Name = "downloads-circle-music", State = IslandState.Compact, Attached = new SampleMusic(), Left = Make(1), MorphFrom = IslandState.Idle };
        yield return new DemoScene { Name = "downloads-list", State = IslandState.Expanded, Attached = Make(1), MorphFrom = IslandState.Idle };
        var menu = Make(0);
        menu.SampleMenu = sample[1];
        yield return new DemoScene { Name = "downloads-menu", State = IslandState.Expanded, Attached = menu };
    }
}

sealed class DownloadsActivity : LiveActivity
{
    readonly Func<IReadOnlyList<DownloadItem>> _items;
    readonly IDownloadActions? _actions;
    readonly Func<bool> _open;
    readonly Action? _looked;
    readonly List<Action> _views = new();
    int _unseen;
    /// Set by a sample scene so that the right-click menu is showing from the start.
    public DownloadItem? SampleMenu;

    public DownloadsActivity(Func<IReadOnlyList<DownloadItem>> items, IDownloadActions? actions, Func<bool> open, Action? looked = null)
        : base("downloads", "Downloads", 20)
    {
        _items = items;
        _actions = actions;
        _open = open;
        _looked = looked;
        IsActive = items().Count > 0;
    }

    public override CircleSide Side => CircleSide.Left;
    public override bool CircleOnly => true;
    public override Size ExpandedSize => new(371, 24 + Math.Clamp(_items().Count, 1, DownloadsView.Rows) * DownloadsView.RowHeight);
    public override bool Open() => _open();

    public void Arrived(int count)
    {
        _unseen += count;
        Refresh();
    }

    public void Refresh()
    {
        foreach (var update in _views) update();
        bool active = _items().Count > 0;
        if (active != IsActive) IsActive = active;
        else if (active) RaiseChanged();
    }

    void Seen()
    {
        if (_unseen == 0) return;
        _unseen = 0;
        foreach (var update in _views) update();
    }

    public override FrameworkElement CreateView(ViewSlot slot)
    {
        if (slot == ViewSlot.Expanded)
        {
            var view = new DownloadsView(_items, _actions);
            if (SampleMenu != null) view.ShowMenu(SampleMenu);
            view.Loaded += (_, _) => { Seen(); _looked?.Invoke(); };
            _views.Add(() => { view.Rebuild(); if (view.IsLoaded) _unseen = 0; });
            return view;
        }
        if (slot == ViewSlot.Trailing) return new Border();
        var icon = new DownloadIcon();
        void Update() => icon.Unseen = _unseen > 0;
        _views.Add(Update);
        Update();
        return icon;
    }
}
