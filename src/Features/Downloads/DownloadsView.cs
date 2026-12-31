using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ShourZnotch.Core;
using ShourZnotch.Features.Tools;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Path = System.IO.Path;

namespace ShourZnotch.Features.Downloads;

/// What the list can do with a file.
interface IDownloadActions
{
    void Open(DownloadItem item);
    void ShowInFolder(DownloadItem item);
    void AddToShelf(DownloadItem item);
    void CopyPath(DownloadItem item);
    void DragOut(DependencyObject source, DownloadItem item);
    bool CanShelve { get; }
}

/// The five latest files. Click opens, drag takes the file out, right-click offers the rest.
sealed class DownloadsView : Grid
{
    public const int Rows = 5;
    public const double RowHeight = 34;

    readonly Func<IReadOnlyList<DownloadItem>> _items;
    readonly IDownloadActions? _actions;
    readonly StackPanel _list = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly Border _menu = new()
    {
        Background = Theme.Freeze(Color.FromRgb(0x1C, 0x1C, 0x1E)), CornerRadius = new CornerRadius(12), Padding = new Thickness(4),
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed,
    };
    readonly Dictionary<string, ImageSource?> _icons = new(StringComparer.OrdinalIgnoreCase);
    Point? _pressed;

    public DownloadsView(Func<IReadOnlyList<DownloadItem>> items, IDownloadActions? actions)
    {
        _items = items;
        _actions = actions;
        Margin = new Thickness(14, 0, 14, 0);
        Children.Add(_list);
        Children.Add(_menu);
        PreviewMouseLeftButtonDown += (_, e) => { if (_menu.Visibility == Visibility.Visible && !_menu.IsMouseOver) { CloseMenu(); e.Handled = true; } };
        Loaded += (_, _) => Rebuild();
        Arrive.On(this, () => _list.Children.OfType<FrameworkElement>());
        Unloaded += (_, _) => { if (!IsLoaded) { CloseMenu(); _icons.Clear(); } };
        Rebuild();
    }

    public void Rebuild()
    {
        _list.Children.Clear();
        var now = DateTime.Now;
        foreach (var item in _items().Take(Rows)) _list.Children.Add(Row(item, now));
    }

    public static string SizeText(long bytes) => bytes < 1024 * 1024 ? $"{Math.Max(1, bytes / 1024)} KB"
        : bytes < 1024L * 1024 * 1024 ? $"{bytes / 1048576.0:0.#} MB" : $"{bytes / 1073741824.0:0.#} GB";

    FrameworkElement Row(DownloadItem item, DateTime now)
    {
        var line = new DockPanel { Margin = new Thickness(8, 0, 8, 0) };

        var icon = new Grid { Width = 20, Height = 20, Margin = new Thickness(0, 0, 10, 0) };
        var glyph = Theme.Icon("\uE8A5", 15, Theme.Secondary);
        icon.Children.Add(glyph);
        DockPanel.SetDock(icon, Dock.Left);
        line.Children.Add(icon);
        LoadIcon(item.Path, icon, glyph);

        var details = Theme.Number(ToolsUi.Ago(item.Written, now), 11.5, FontWeights.Medium, Theme.Secondary);
        details.Margin = new Thickness(10, 0, 0, 0);
        DockPanel.SetDock(details, Dock.Right);
        line.Children.Add(details);
        line.Children.Add(Theme.Text(item.Name, 13, FontWeights.SemiBold));

        var button = ToolsUi.Flat(line, () => _actions?.Open(item), "Open " + item.Name, 10);
        button.Height = RowHeight;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.PreviewMouseLeftButtonDown += (_, e) => _pressed = e.GetPosition(this);
        button.PreviewMouseLeftButtonUp += (_, _) => _pressed = null;
        button.PreviewMouseMove += (_, e) =>
        {
            if (_pressed is not { } from || e.LeftButton != MouseButtonState.Pressed) return;
            var moved = e.GetPosition(this) - from;
            if (Math.Abs(moved.X) < 6 && Math.Abs(moved.Y) < 6) return;
            _pressed = null;
            button.ReleaseMouseCapture();
            _actions?.DragOut(button, item);
        };
        button.PreviewMouseRightButtonUp += (_, e) => { e.Handled = true; ShowMenu(item); };
        return button;
    }

    public void ShowMenu(DownloadItem item)
    {
        var items = new StackPanel { Orientation = Orientation.Horizontal };
        void Add(string text, Action action)
        {
            var button = Theme.TextButton(text, () => { CloseMenu(); action(); });
            button.Margin = new Thickness(3);
            items.Children.Add(button);
        }
        Add("Show in folder", () => _actions?.ShowInFolder(item));
        if (_actions?.CanShelve ?? true) Add("Add to shelf", () => _actions?.AddToShelf(item));
        Add("Copy path", () => _actions?.CopyPath(item));

        var box = new StackPanel();
        var name = Theme.Text(item.Name, 11.5, FontWeights.Medium, Theme.Secondary);
        name.MaxWidth = 300;
        name.Margin = new Thickness(8, 4, 8, 2);
        box.Children.Add(name);
        box.Children.Add(items);
        _menu.Child = box;
        _menu.Visibility = Visibility.Visible;
        _list.Opacity = 0.25;
    }

    void CloseMenu()
    {
        _menu.Visibility = Visibility.Collapsed;
        _menu.Child = null;
        _list.Opacity = 1;
    }

    /// The Explorer icon or thumbnail at 32 px, loaded when the list is shown.
    async void LoadIcon(string path, Grid into, TextBlock glyph)
    {
        if (_actions == null) return;                     // sample scenes have no files
        if (!_icons.TryGetValue(path, out var image))
        {
            image = await Thumbnail(path);
            _icons[path] = image;
        }
        if (image == null) return;
        glyph.Visibility = Visibility.Collapsed;
        into.Children.Add(new Image { Source = image, Width = 20, Height = 20 });
    }

    static async Task<ImageSource?> Thumbnail(string path)
    {
        try
        {
            return await Task.Run(async () =>
            {
                var file = await StorageFile.GetFileFromPathAsync(path);
                using var picture = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, 32);
                if (picture == null || picture.Size == 0 || picture.Size > 4_000_000) return null;
                using var bytes = new MemoryStream();
                using (var stream = picture.AsStreamForRead()) await stream.CopyToAsync(bytes);
                bytes.Position = 0;
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = bytes;
                image.DecodePixelWidth = 32;
                image.EndInit();
                image.Freeze();
                return (ImageSource)image;
            });
        }
        catch (Exception) { return null; }               // no icon: the row keeps the plain file symbol
    }
}
