using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ShourZnotch.Core;
using IOPath = System.IO.Path;

namespace ShourZnotch.Features.Tools;

public sealed class ShelfFeature : IslandFeature, IShelfService
{
    ShelfStore? _store;             // kept after Stop: a page that was built earlier still shows the right list
    FeatureContext? _context;

    public override string Id => "shelf";
    public override string Name => "File shelf";
    public override string Description => "Drop files on the island and drag them out again later.";
    public override int Order => 10;

    public int Count => _store?.Items.Count ?? 0;

    public void Add(IEnumerable<string> paths)
    {
        var context = _context;
        if (context == null) return;
        var list = paths.ToArray();
        if (context.Dispatcher.CheckAccess()) _store?.Add(list);
        else context.Ui(() => _store?.Add(list));
    }

    public override void Start(FeatureContext context)
    {
        _context = context;
        _store ??= new ShelfStore(IOPath.Combine(context.Settings.DataDirectory, "shelf.json"), context.Log);
        context.Services.Add<IShelfService>(this);
    }

    public override void Stop()
    {
        _context?.Services.Remove<IShelfService>(this);
        _context = null;
    }

    public override IEnumerable<PanelPage> GetPages()
    {
        yield return Page(() => new ShelfPage(_store!, _context));
    }

    static PanelPage Page(Func<FrameworkElement> create) => new()
    {
        Id = "shelf", Title = "Shelf", Glyph = "\uE7B8", Order = 10, Height = 240, Create = create,
    };

    public override FrameworkElement CreateSettingsView(FeatureContext context) => SettingsUi.Section("Shelf",
        new TextBlock
        {
            Text = "The shelf only remembers where your files are (up to 50). It never moves or deletes them. "
                 + "Saving as JPG or PNG makes a new copy beside the original.",
            TextWrapping = TextWrapping.Wrap,
        });

    public override IEnumerable<DemoScene> GetDemoScenes()
    {
        yield return new DemoScene { Name = "shelf-page", State = IslandState.Panel, Page = Page(() => Sample(false)) };
        yield return new DemoScene { Name = "shelf-menu", State = IslandState.Panel, Page = Page(() => Sample(true)) };
        yield return new DemoScene { Name = "shelf-empty", State = IslandState.Panel, Page = Page(() => new ShelfPage(new ShelfStore(null), null)) };
    }

    static ShelfPage Sample(bool menu)
    {
        var store = new ShelfStore(null);
        store.Add(new[]
        {
            @"C:\Samples\Atrium view 03.png", @"C:\Samples\Section A-A.pdf", @"C:\Samples\Site plan.jpg",
            @"C:\Samples\Old facade study.png", @"C:\Samples\Jury boards", @"C:\Samples\Massing model.mp4",
        });
        var items = store.Items;
        items[0].Thumbnail = SampleArt(Color.FromRgb(0x5B, 0x8D, 0xEF), Color.FromRgb(0xF2, 0xB0, 0x86));
        items[2].Thumbnail = SampleArt(Color.FromRgb(0x87, 0xA8, 0x78), Color.FromRgb(0xE8, 0xE2, 0xCF));
        items[3].Missing = true;
        items[4].Folder = true;
        var page = new ShelfPage(store, null);
        page.Select(items[0]);
        if (menu) page.ShowMenu();
        return page;
    }

    static ImageSource SampleArt(Color sky, Color ground)
    {
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open())
        {
            dc.DrawRectangle(new LinearGradientBrush(sky, ground, 90), null, new Rect(0, 0, 160, 110));
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0)), null, new Rect(34, 52, 46, 58));
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x80, 0, 0, 0)), null, new Rect(80, 34, 40, 76));
        }
        var image = new DrawingImage(drawing);
        image.Freeze();
        return image;
    }
}

/// The page: a row of tiles that can be dragged out, with a small menu drawn inside the island.
sealed class ShelfPage : Grid
{
    readonly ShelfStore _store;
    readonly FeatureContext? _context;
    readonly WrapPanel _tiles = new() { Margin = new Thickness(2, 0, 0, 12) };
    readonly TextBlock _count = Theme.Text("", 12.5, FontWeights.SemiBold, Theme.Secondary);
    readonly FrameworkElement _dragAll;
    readonly Button _clear, _clearMissing;
    readonly Grid _empty, _menu = new() { Visibility = Visibility.Collapsed };
    readonly HashSet<ShelfItem> _selected = new();
    readonly Dictionary<ShelfItem, Border> _marks = new();
    readonly DispatcherTimer _noteTimer = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(4) };
    string? _note;

    public ShelfPage(ShelfStore store, FeatureContext? context)
    {
        _store = store;
        _context = context;
        Background = Brushes.Transparent;
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) });
        RowDefinitions.Add(new RowDefinition());

        var header = new DockPanel { Margin = new Thickness(8, 0, 8, 6) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(buttons, Dock.Right);
        _clearMissing = ToolsUi.Chip("Clear missing", () => _store.RemoveMissing());
        _dragAll = DragChip();
        _clear = ToolsUi.Chip("Clear", () => _store.Clear());
        _clear.ToolTip = "Takes everything off the shelf. Your files stay where they are.";
        foreach (var button in new[] { _clearMissing, _dragAll, _clear })
        {
            button.Margin = new Thickness(6, 0, 0, 0);
            buttons.Children.Add(button);
        }
        header.Children.Add(buttons);
        header.Children.Add(_count);
        Children.Add(header);

        var scroll = ToolsUi.Scroll(_tiles);
        SetRow(scroll, 1);
        Children.Add(scroll);

        var icon = Theme.Icon("\uE7B8", 24, Theme.Tertiary);
        var words = ToolsUi.Centred("Drop files here", 13);
        words.Margin = new Thickness(0, 8, 0, 0);
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 18) };
        stack.Children.Add(icon);
        stack.Children.Add(words);
        _empty = new Grid();
        _empty.Children.Add(stack);
        SetRowSpan(_empty, 2);
        Children.Add(_empty);

        SetRowSpan(_menu, 2);
        Children.Add(_menu);

        MouseLeftButtonDown += (_, _) => SelectOnly(null);
        _noteTimer.Tick += (_, _) => { _noteTimer.Stop(); _note = null; Header(); };
        ToolsUi.WhileShown(this,
            () => { _store.Changed += Rebuild; Rebuild(); _ = RefreshAsync(); },
            () => { _store.Changed -= Rebuild; _menu.Visibility = Visibility.Collapsed; });
        Rebuild();
    }

    // ---------- content ----------

    void Rebuild()
    {
        _selected.IntersectWith(_store.Items);
        _tiles.Children.Clear();
        _marks.Clear();
        foreach (var item in _store.Items) _tiles.Children.Add(Tile(item));
        _empty.Visibility = _store.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Header();
        if (IsLoaded) _ = ThumbnailsAsync();
    }

    void Header()
    {
        int n = _store.Items.Count;
        _count.Text = _note ?? (n == 0 ? "" : _selected.Count > 1 ? $"{_selected.Count} of {n} selected" : $"{n} item{(n == 1 ? "" : "s")}");
        _clear.Visibility = _dragAll.Visibility = n == 0 ? Visibility.Collapsed : Visibility.Visible;
        _clearMissing.Visibility = _store.Items.Any(i => i.Missing) ? Visibility.Visible : Visibility.Collapsed;
    }

    void Note(string text)
    {
        _note = text;
        _noteTimer.Stop(); _noteTimer.Start();
        Header();
    }

    async Task RefreshAsync()
    {
        try
        {
            if (await _store.RefreshAsync()) Rebuild();
            else await ThumbnailsAsync();
        }
        catch (Exception ex) { _context?.Log($"Shelf refresh: {ex.Message}"); }
    }

    async Task ThumbnailsAsync()
    {
        if (_context == null) return;       // samples bring their own pictures
        foreach (var item in _store.Items.Where(i => !i.ThumbnailAsked && !i.Missing).ToList())
        {
            item.ThumbnailAsked = true;
            item.Thumbnail = await ShelfFiles.ThumbnailAsync(item.Path, item.Folder);
            if (item.Thumbnail != null && _marks.TryGetValue(item, out var mark) && mark.Child is Grid grid)
                Picture((Grid)grid.Children[0], item);
        }
    }

    static void Picture(Grid holder, ShelfItem item)
    {
        holder.Children.Clear();
        holder.Children.Add(item.Missing ? Theme.Icon("\uE7BA", 26, Theme.Secondary)
            : item.Thumbnail != null ? new Image { Source = item.Thumbnail, Stretch = Stretch.Uniform }
            : Theme.Icon(ShelfFiles.Glyph(item), 30, Theme.Secondary));
    }

    FrameworkElement Tile(ShelfItem item)
    {
        var holder = new Grid { Height = 58, Width = 76 };
        Picture(holder, item);
        var name = Theme.Text(item.Name, 11.5, FontWeights.Medium, item.Missing ? Theme.Tertiary : Theme.Primary);
        name.TextAlignment = TextAlignment.Center;
        name.Margin = new Thickness(3, 6, 3, 0);
        var grid = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        grid.Children.Add(holder);
        Grid.SetRow(name, 1);
        grid.Children.Add(name);
        var tile = new Border
        {
            Width = 88, Height = 96, Margin = new Thickness(6, 0, 6, 6), CornerRadius = new CornerRadius(12),
            Background = _selected.Contains(item) ? ToolsUi.Selected : Brushes.Transparent,
            Child = grid, ToolTip = item.Missing ? $"Missing: {item.Path}" : item.Path, Cursor = Cursors.Hand,
        };
        global::System.Windows.Automation.AutomationProperties.SetName(tile, item.Name);
        _marks[item] = tile;

        tile.MouseEnter += (_, _) => { if (!_selected.Contains(item)) tile.Background = Theme.Fill; };
        tile.MouseLeave += (_, _) => { if (!_selected.Contains(item)) tile.Background = Brushes.Transparent; };

        // a press that moves far enough is a drag out; one that does not is a click
        Point from = default;
        bool pressed = false, narrow = false;
        tile.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (e.ClickCount == 2) { pressed = false; Open(new[] { item }); return; }
            bool ctrl = ToolsNative.GetAsyncKeyState(ToolsNative.VK_CONTROL) < 0;     // our window is usually not the focused one
            narrow = !ctrl && _selected.Contains(item);
            if (ctrl) Toggle(item);
            else if (!_selected.Contains(item)) SelectOnly(item);
            from = e.GetPosition(this);
            pressed = true;
            tile.CaptureMouse();
        };
        tile.MouseMove += (_, e) =>
        {
            if (!pressed || e.LeftButton != MouseButtonState.Pressed || !Far(e.GetPosition(this) - from)) return;
            pressed = false;
            tile.ReleaseMouseCapture();
            DragOut(tile, _selected.Contains(item) ? Ordered(_selected) : new[] { item });
        };
        tile.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (pressed && narrow) SelectOnly(item);
            pressed = false;
            tile.ReleaseMouseCapture();
        };
        tile.LostMouseCapture += (_, _) => pressed = false;
        tile.MouseRightButtonDown += (_, e) => e.Handled = true;
        tile.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;           // otherwise the island shows its own menu
            if (!_selected.Contains(item)) SelectOnly(item);
            ShowMenu();
        };
        return tile;
    }

    FrameworkElement DragChip()
    {
        var label = Theme.Text("Drag all", 12.5, FontWeights.SemiBold);
        label.Margin = new Thickness(11, 0, 11, 0);
        var chip = new Border
        {
            Height = 28, CornerRadius = new CornerRadius(14), Background = Theme.Fill, Child = label, Cursor = Cursors.Hand,
            ToolTip = "Press here and drag to take every file at once",
        };
        global::System.Windows.Automation.AutomationProperties.SetName(chip, "Drag all");
        Point from = default;
        bool pressed = false;
        chip.MouseLeftButtonDown += (_, e) => { e.Handled = true; from = e.GetPosition(this); pressed = true; chip.CaptureMouse(); };
        chip.MouseMove += (_, e) =>
        {
            if (!pressed || e.LeftButton != MouseButtonState.Pressed || !Far(e.GetPosition(this) - from)) return;
            pressed = false;
            chip.ReleaseMouseCapture();
            DragOut(chip, _store.Items.ToList());
        };
        chip.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (pressed) Note("Hold the button down and drag it out");
            pressed = false;
            chip.ReleaseMouseCapture();
        };
        return chip;
    }

    static bool Far(Vector d) => Math.Abs(d.X) > SystemParameters.MinimumHorizontalDragDistance
                                 || Math.Abs(d.Y) > SystemParameters.MinimumVerticalDragDistance;

    // ---------- selection ----------

    public void Select(ShelfItem item) => SelectOnly(item);

    void SelectOnly(ShelfItem? item)
    {
        _selected.Clear();
        if (item != null) _selected.Add(item);
        Mark();
    }

    void Toggle(ShelfItem item)
    {
        if (!_selected.Remove(item)) _selected.Add(item);
        Mark();
    }

    void Mark()
    {
        foreach (var (item, tile) in _marks) tile.Background = _selected.Contains(item) ? ToolsUi.Selected : Brushes.Transparent;
        Header();
    }

    IReadOnlyList<ShelfItem> Ordered(HashSet<ShelfItem> set) => _store.Items.Where(set.Contains).ToList();

    // ---------- actions ----------

    void DragOut(DependencyObject source, IReadOnlyList<ShelfItem> items)
    {
        var paths = items.Select(i => i.Path).Where(p => File.Exists(p) || Directory.Exists(p)).ToArray();
        if (paths.Length == 0) { Note("Those files are no longer there"); return; }
        using var hold = _context?.Island.HoldOpen();
        try { DragDrop.DoDragDrop(source, ShelfDrag.Data(paths), ShelfDrag.Effects); }
        catch (Exception ex) { _context?.Log($"Drag out failed: {ex.Message}"); }
    }

    void Open(IEnumerable<ShelfItem> items)
    {
        if (_context == null) return;
        ToolsNative.AllowSetForegroundWindow(-1);
        foreach (var item in items.Take(10))
        {
            try { Process.Start(new ProcessStartInfo(item.Path) { UseShellExecute = true })?.Dispose(); }
            catch (Exception ex) { _context.Log($"Could not open a shelf file: {ex.Message}"); Note($"Could not open {item.Name}"); return; }
        }
        _context.Island.Collapse();
    }

    void ShowInFolder(ShelfItem item)
    {
        if (_context == null) return;
        ToolsNative.AllowSetForegroundWindow(-1);
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{item.Path}\""))?.Dispose(); }
        catch (Exception ex) { _context.Log($"Could not show the folder: {ex.Message}"); }
        _context.Island.Collapse();
    }

    void Copy(IReadOnlyList<ShelfItem> items)
    {
        if (_context == null) return;
        var paths = items.Where(i => !i.Missing).Select(i => i.Path).ToArray();
        if (paths.Length == 0) return;
        try
        {
            var data = new DataObject();
            data.SetData(DataFormats.FileDrop, paths);
            Clipboard.SetDataObject(data, true);
            Note(paths.Length == 1 ? "Copied. Paste it in any folder" : $"Copied {paths.Length} files");
        }
        catch (Exception ex) { _context.Log($"Copy failed: {ex.Message}"); Note("The clipboard was busy. Try again"); }
    }

    public async Task ConvertAsync(IReadOnlyList<ShelfItem> items, bool jpg)
    {
        var made = new List<string>();
        int failed = 0;
        Note("Saving...");
        foreach (var item in items.Where(i => !i.Missing && ShelfFiles.IsPicture(i.Path)))
        {
            var source = item.Path;
            try { made.Add(await Task.Run(() => ShelfFiles.Convert(source, jpg))); }
            catch (Exception ex) { failed++; _context?.Log($"Could not convert a picture: {ex.Message}"); }
        }
        _store.Add(made);
        Note(failed > 0 ? "Some pictures could not be saved" : $"Saved {made.Count} {(made.Count == 1 ? "copy" : "copies")} beside the original");
    }

    public void ShowMenu()
    {
        var items = Ordered(_selected);
        if (items.Count == 0) return;
        bool pictures = items.Any(i => !i.Missing && ShelfFiles.IsPicture(i.Path));
        bool present = items.Any(i => !i.Missing);

        var grid = new global::System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        void Item(string glyph, string text, bool enabled, Action action)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(Theme.Icon(glyph, 14));
            var label = Theme.Text(text, 13, FontWeights.Normal);
            label.Margin = new Thickness(10, 0, 0, 0);
            row.Children.Add(label);
            var button = ToolsUi.Flat(row, () => { _menu.Visibility = Visibility.Collapsed; action(); }, text, 9);
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            row.Margin = new Thickness(10, 0, 8, 0);
            button.Height = 32;
            button.IsEnabled = enabled;
            grid.Children.Add(button);
        }
        Item("\uE8A5", "Open", present, () => Open(items.Where(i => !i.Missing)));
        Item("\uE838", "Show in folder", present, () => ShowInFolder(items.First(i => !i.Missing)));
        Item("\uE8C8", "Copy", present, () => Copy(items));
        Item("\uE91B", "Save as JPG", pictures, () => _ = ConvertAsync(items, true));
        Item("\uE8B9", "Save as PNG", pictures, () => _ = ConvertAsync(items, false));
        Item("\uE711", "Take off shelf", true, () => _store.Remove(items));

        var title = Theme.Text(items.Count == 1 ? items[0].Name : $"{items.Count} items", 13, FontWeights.SemiBold, Theme.Secondary);
        title.Margin = new Thickness(10, 2, 10, 6);
        var card = new StackPanel();
        card.Children.Add(title);
        card.Children.Add(grid);

        var scrim = new Border { Background = Theme.Freeze(Color.FromArgb(0xB0, 0, 0, 0)) };
        scrim.MouseLeftButtonDown += (_, e) => { e.Handled = true; _menu.Visibility = Visibility.Collapsed; };
        scrim.MouseRightButtonUp += (_, e) => { e.Handled = true; _menu.Visibility = Visibility.Collapsed; };
        var box = new Border
        {
            Child = card, Background = ToolsUi.Solid, CornerRadius = new CornerRadius(16), Padding = new Thickness(8, 8, 8, 8), Width = 320,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        box.MouseRightButtonUp += (_, e) => e.Handled = true;
        _menu.Children.Clear();
        _menu.Children.Add(scrim);
        _menu.Children.Add(box);
        _menu.Visibility = Visibility.Visible;
    }
}

/// What a drag from the shelf carries. Move is never allowed, so a drop cannot relocate the original files.
static class ShelfDrag
{
    public const DragDropEffects Effects = DragDropEffects.Copy | DragDropEffects.Link;

    public static DataObject Data(string[] paths)
    {
        var data = new DataObject();
        data.SetData(DataFormats.FileDrop, paths);
        data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes((int)DragDropEffects.Copy)));
        return data;
    }
}
