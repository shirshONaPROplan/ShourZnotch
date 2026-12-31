using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ShourZnotch.Core;

/// The big panel: a 60 DIP header (tabs, pin, settings) above one page at a time.
/// Always laid out at 560 x 400; the island outline clips it to the current page's height.
sealed class PanelView : Canvas
{
    const double FullHeight = 400;

    sealed class Host
    {
        public required string Id;
        public required Grid Root;
        public readonly TranslateTransform Move = new();
        public Tween Opacity = new(0), Slide = new(0);   // both always continue from the current value
        public bool Leaving;
    }

    readonly Action _wake;
    readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal };
    readonly ScrollViewer _tabScroll;
    readonly Button _pin, _settings;
    readonly TextBlock _empty = Theme.Text("Turn on features in Settings", 15, FontWeights.Normal, Theme.Secondary);
    readonly Grid _pageArea = new() { Width = Metrics.PanelWidth - 2 * Metrics.PanelPadding, Height = FullHeight - Metrics.PanelHeader, ClipToBounds = true };
    readonly Dictionary<string, FrameworkElement> _created = new();
    readonly Dictionary<string, Border> _tabMarks = new();
    // one highlight behind the tabs; its leading edge moves first and the other catches up
    static readonly SpringConfig Lead = new(0.22, 0.90), Trail = new(0.36, 0.90);
    readonly Border _glide = new()
    {
        Width = 32, Height = 32, CornerRadius = new CornerRadius(16), Background = Theme.Fill,
        HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false, Visibility = Visibility.Collapsed,
    };
    Spring _from = new(0, Lead), _to = new(0, Lead);
    readonly List<Host> _hosts = new();
    IReadOnlyList<PanelPage> _pages = Array.Empty<PanelPage>();
    string? _current;
    bool _pinned;

    public PanelView(Action wake)
    {
        _wake = wake;
        Width = Metrics.PanelWidth; Height = FullHeight;

        _tabScroll = new ScrollViewer
        {
            Content = new Grid { Children = { _glide, _tabs } },
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Height = 32, Width = 260, Focusable = false,
        };
        _tabScroll.PreviewMouseWheel += (_, e) => { e.Handled = true; HeaderWheel?.Invoke(e.Delta); };
        SetTop(_tabScroll, 14);
        Children.Add(_tabScroll);

        _pin = Theme.IconButton("\uE718", 14, 32, "Keep the panel open", () => PinClicked?.Invoke());
        _settings = Theme.IconButton("\uE713", 14, 32, "Settings", () => SettingsClicked?.Invoke());
        SetLeft(_pin, Metrics.PanelWidth - Metrics.PanelPadding - 64 - 2); SetTop(_pin, 14);
        SetLeft(_settings, Metrics.PanelWidth - Metrics.PanelPadding - 32); SetTop(_settings, 14);
        Children.Add(_pin);
        Children.Add(_settings);

        SetLeft(_pageArea, Metrics.PanelPadding); SetTop(_pageArea, Metrics.PanelHeader);
        Children.Add(_pageArea);

        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.VerticalAlignment = VerticalAlignment.Top;
        _empty.Margin = new Thickness(0, 50, 0, 0);
    }

    public event Action<string>? PageRequested;
    /// The wheel over the tab strip (the scroller there would otherwise swallow it).
    public event Action<int>? HeaderWheel;
    public event Action? PinClicked;
    public event Action? SettingsClicked;
    public string? CurrentPageId => _current;

    public bool Pinned
    {
        set
        {
            if (_pinned == value) return;
            _pinned = value;
            ((TextBlock)_pin.Content).Text = value ? "\uE77A" : "\uE718";
            _pin.ToolTip = value ? "Let the panel close by itself" : "Keep the panel open";
        }
    }

    /// The page's element, or null if it has not been shown yet.
    public FrameworkElement? CurrentPage => _current != null && _created.TryGetValue(_current, out var e) ? e : null;

    public void SetPages(IReadOnlyList<PanelPage> pages)
    {
        _pages = pages;
        foreach (var id in _created.Keys.Where(k => !pages.Any(p => p.Id == k)).ToList()) _created.Remove(id);
        // A removed page's host must go too, or showing it again would reuse the old view.
        foreach (var host in _hosts.Where(h => !pages.Any(p => p.Id == h.Id)).ToList())
        {
            host.Root.Children.Clear();
            _pageArea.Children.Remove(host.Root);
            _hosts.Remove(host);
            if (host.Id == _current) _current = null;
        }
        _tabs.Children.Clear();
        _tabMarks.Clear();
        foreach (var page in pages)
        {
            var id = page.Id;
            var button = Theme.IconButton(page.Glyph, 15, 32, page.Title, () => PageRequested?.Invoke(id));
            var mark = new Border { CornerRadius = new CornerRadius(16), Child = button, Margin = new Thickness(2, 0, 2, 0) };
            _tabMarks[id] = mark;
            _tabs.Children.Add(mark);
        }
        Layout();
        Mark(false);
    }

    /// The tabs sit in the middle of the header.
    void Layout()
    {
        double width = Math.Min(_pages.Count * 36, 270);
        _tabScroll.Width = width;
        SetLeft(_tabScroll, (Metrics.PanelWidth - width) / 2);
    }

    void Mark(bool animate)
    {
        foreach (var (id, mark) in _tabMarks) mark.Opacity = id == _current ? 1 : 0.45;

        int index = IndexOf(_current);
        if (index < 0) { _glide.Visibility = Visibility.Collapsed; return; }
        double left = 36 * index + 2, right = left + 32;
        if (!animate || _glide.Visibility != Visibility.Visible) { _from.Snap(left); _to.Snap(right); }
        else
        {
            bool onwards = left > _from.Target;
            _from.Config = onwards ? Trail : Lead;
            _to.Config = onwards ? Lead : Trail;
            _from.Target = left; _to.Target = right;
        }
        _glide.Visibility = Visibility.Visible;
        PlaceGlide();
    }

    void PlaceGlide()
    {
        _glide.Margin = new Thickness(_from.Value, 0, 0, 0);
        _glide.Width = Math.Max(0, _to.Value - _from.Value);
    }

    internal Rect Glide => _glide.Visibility == Visibility.Visible ? new Rect(_glide.Margin.Left, 0, _glide.Width, _glide.Height) : Rect.Empty;

    /// Shows a page; with animate it slides in the direction of travel.
    public void Show(PanelPage? page, bool animate)
    {
        if (page == null)
        {
            Clear();
            _current = null;
            _pageArea.Children.Add(_empty);
            Mark(false);
            return;
        }

        var shown = _hosts.Find(h => h.Id == page.Id && !h.Leaving);
        if (shown != null)
        {
            shown.Root.Height = page.Height - Metrics.PanelHeader;
            return;
        }

        int from = IndexOf(_current), to = IndexOf(page.Id);
        int direction = from >= 0 && to >= 0 && to < from ? -1 : 1;
        _current = page.Id;
        _pageArea.Children.Remove(_empty);
        Mark(animate);
        if (_tabMarks.TryGetValue(page.Id, out var tab)) tab.BringIntoView();

        if (!animate) Clear();
        foreach (var old in _hosts)
            if (!old.Leaving) { old.Leaving = true; old.Opacity.Start(0, 0.2); old.Slide.Start(-24 * direction, 0.2); }

        var host = _hosts.Find(h => h.Id == page.Id);
        if (host == null)
        {
            var view = View(page);
            IslandSurface.Detach(view);
            host = new Host { Id = page.Id, Root = new Grid { Width = _pageArea.Width, VerticalAlignment = VerticalAlignment.Top, Children = { view } } };
            host.Root.RenderTransform = host.Move;
            host.Slide.Snap(24 * direction);
            _hosts.Add(host);
            _pageArea.Children.Add(host.Root);
        }
        host.Root.Height = page.Height - Metrics.PanelHeader;
        host.Leaving = false;
        if (animate) { host.Opacity.Start(1, 0.2); host.Slide.Start(0, 0.2); }
        else { host.Opacity.Snap(1); host.Slide.Snap(0); }
        foreach (var h in _hosts) Apply(h);
        _wake();
    }

    int IndexOf(string? id)
    {
        for (int i = 0; i < _pages.Count; i++) if (_pages[i].Id == id) return i;
        return -1;
    }

    FrameworkElement View(PanelPage page)
    {
        if (_created.TryGetValue(page.Id, out var view)) return view;
        view = null!;
        Log.Try($"page {page.Id}", () => view = page.Create());
        view ??= Theme.Text("This page could not be opened.", 13, FontWeights.Normal, Theme.Secondary);
        _created[page.Id] = view;
        return view;
    }

    void Clear()
    {
        foreach (var host in _hosts) host.Root.Children.Clear();
        _hosts.Clear();
        _pageArea.Children.Clear();
    }

    static void Apply(Host h)
    {
        h.Root.Opacity = h.Opacity.Value;
        h.Move.X = h.Slide.Value;
        h.Root.IsHitTestVisible = !h.Leaving;
    }

    public bool Step(double dt)
    {
        bool moving = _from.Step(dt) | _to.Step(dt);
        PlaceGlide();
        for (int i = _hosts.Count - 1; i >= 0; i--)
        {
            var h = _hosts[i];
            moving |= h.Opacity.Step(dt);
            moving |= h.Slide.Step(dt);
            Apply(h);
            if (h.Leaving && !h.Opacity.IsMoving)
            {
                h.Root.Children.Clear();
                _pageArea.Children.Remove(h.Root);
                _hosts.RemoveAt(i);
            }
        }
        return moving;
    }
}
