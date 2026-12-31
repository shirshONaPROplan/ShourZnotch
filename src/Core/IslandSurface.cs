using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace ShourZnotch.Core;

/// What the island should look like. The controller (or a snapshot) fills one in and hands it to the surface.
sealed class SurfaceState
{
    public required IslandState State;
    public required IslandLook Look;
    public LiveActivity? Attached;
    public LiveActivity? Right;
    public LiveActivity? Left;
    public LiveActivity? Outer;
    public IslandAlert? Alert;
    public PanelPage? Page;
    /// Colour of the thin line; null = black.
    public Color? LineColour;
}

/// A timed 0..1 style value (ease-out cubic) that is advanced only by Step, so snapshots match live behaviour.
struct Tween
{
    public double Value;
    double _from, _to, _t, _delay, _duration;
    bool _moving;

    public Tween(double value) { this = default; Value = _from = _to = value; }

    public readonly double Target => _to;
    public readonly bool IsMoving => _moving;

    public void Snap(double value) { Value = _from = _to = value; _moving = false; }

    /// Always starts from the current value, so reversing half way never jumps.
    public void Start(double to, double duration, double delay = 0)
    {
        _from = Value; _to = to; _t = 0; _delay = delay; _duration = Math.Max(0.001, duration);
        _moving = _from != to;
    }

    public bool Step(double dt)
    {
        if (!_moving) return false;
        _t += dt;
        double p = Math.Clamp((_t - _delay) / _duration, 0, 1);
        double q = 1 - p;
        Value = _from + (_to - _from) * (1 - q * q * q);
        if (p >= 1) { Value = _to; _moving = false; }
        return _moving;
    }
}

/// Draws the shared outline geometry, filled or stroked. The geometry is reopened in place each frame.
sealed class ShapeVisual : FrameworkElement
{
    readonly Geometry _geometry;
    readonly Brush? _fill;
    readonly Pen? _pen;

    public ShapeVisual(Geometry geometry, Brush? fill, Pen? pen)
    {
        _geometry = geometry; _fill = fill; _pen = pen;
    }

    protected override void OnRender(DrawingContext dc) => dc.DrawGeometry(_fill, _pen, _geometry);
}

/// The whole island as a visual tree: outline, content layers, shared elements, circles and dots.
/// No OS calls. Lay it out at 640 x 440, call Apply for a new state and Step until it returns false.
sealed class IslandSurface : Canvas
{
    const double Cx = Metrics.WindowWidth / 2;

    // ---------- content layers ----------

    sealed class Part
    {
        public required FrameworkElement Element;
        public int Group;
        public double BaseOpacity, SetOpacity;
        public Transform BaseTransform = Transform.Identity;
        public TranslateTransform Rise = new();
        public Transform SetTransform = Transform.Identity;
        public Tween In = new(1);
    }

    sealed class Layer
    {
        public required object Owner;
        public required string Slot;
        public required Grid Root;
        public bool Large;                     // Expanded / Panel style: follows the body width
        public Size Size;
        public IslandLook Look;
        public bool Leaving;
        public readonly ScaleTransform Scale = new();
        public BlurEffect? Blur;
        public Tween Opacity = new(0), BlurRadius = new(0), Mix = new(1);
        public double ScaleFrom = 1, ScaleNow = 1;
        public readonly List<Part> Parts = new();
        /// Side content of compact and wide layouts: rides the body edges (+1 = left side, -1 = right side).
        public readonly List<(TranslateTransform Move, int Sign)> Edges = new();
    }

    readonly StreamGeometry _geometry = new();
    readonly SolidColorBrush _fill = new(Colors.Black);
    readonly SolidColorBrush _strokeBrush = new(Colors.Transparent);
    readonly ShapeVisual _outline, _stroke;

    // Glass: clear, with what is behind showing through, a soft lens glow inside the edge and a bright rim that
    // catches the light at two corners. No blur and no bending: a window drawn pixel by pixel on the processor cannot
    // see what is behind it.
    static readonly Color GlassBody = Color.FromArgb(0x80, 0x14, 0x20, 0x24);
    static readonly Brush Shine = Glaze(new Point(0, 0), new Point(0.25, 1),
        (0x3A, 0xFFFFFF, 0), (0x14, 0xFFFFFF, 0.35), (0x04, 0xFFFFFF, 0.65), (0x22, 0xFFFFFF, 1));
    internal static readonly Brush Rim = Glaze(new Point(0, 0), new Point(1, 1),
        (0xF5, 0xFFFFFF, 0), (0x70, 0xFFFFFF, 0.2), (0x30, 0xFFFFFF, 0.5), (0x90, 0x7CC8FF, 0.8), (0xF0, 0xFFFFFF, 1));
    static readonly Brush Lens = Glaze(new Point(0, 0), new Point(0, 1),
        (0x2C, 0xFFFFFF, 0), (0x08, 0xFFFFFF, 0.45), (0x24, 0xD8F0FF, 1));

    static Brush Glaze(Point from, Point to, params (byte Alpha, int Rgb, double At)[] stops)
    {
        var brush = new LinearGradientBrush { StartPoint = from, EndPoint = to };
        foreach (var (alpha, rgb, at) in stops)
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(alpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb), at));
        brush.Freeze();
        return brush;
    }

    readonly ShapeVisual _lens, _rim;
    readonly ShapeVisual _shine;
    // the glow lies under the body, so only the half of each line outside the shape is seen: a soft edge in three steps
    readonly SolidColorBrush _nearGlow = new(Colors.Transparent), _midGlow = new(Colors.Transparent), _farGlow = new(Colors.Transparent);
    ShapeVisual[] _glow = [];
    bool _glass;
    Color Body => _glass ? GlassBody : Colors.Black;

    public bool Glass
    {
        get => _glass;
        set
        {
            if (_glass == value) return;
            _glass = value;
            _circles.Glass = value;
            _strip.Glass = value;
            if (_state != null) Apply(_state);
        }
    }
    readonly Canvas _body = new(), _clipHost = new(), _content = new(), _dots = new();
    readonly ScaleTransform _bodyScale = new(1, 1);
    readonly TranslateTransform _bodyMove = new(Cx, 0);
    readonly SharedLayer _shared = new();
    readonly DetachedLayer _circles;
    readonly PressLight _light = new();
    readonly List<Layer> _layers = new();
    readonly Dictionary<(LiveActivity, ViewSlot), FrameworkElement> _views = new();
    readonly Dictionary<LiveActivity, IReadOnlyList<SharedElement>> _elements = new();
    readonly Dictionary<string, Dot> _indicators = new();
    readonly Dictionary<string, Sign> _marks = new();
    // the time beside a song, and the capsule beside the island
    readonly TextBlock _beside = ClockText.Create();
    readonly SideCapsule _strip = new() { Opacity = 0, IsHitTestVisible = false };
    bool _noted;
    Tween _besideShown = new(0), _stripShown = new(0);
    /// The middle of the time, from the middle of the island: it has the left end of the pill.
    double BesideX => 35 - _w.Target / 2;
    PanelView? _panel;
    readonly TextBlock _clock = ClockText.Create();
    SurfaceState? _state;

    Spring _w = new(126, Springs.Open), _h = new(36.67, Springs.Open), _r = new(18.3, Springs.Open),
           _s = new(0, Springs.Open), _top = new(Metrics.PillTop, Springs.Open), _swell = new(1, Springs.Swell);
    SpringConfig _config = Springs.Open;
    Color _fillFrom = Colors.Black, _fillTo = Colors.Black, _strokeFrom = Colors.Transparent, _strokeTo = Colors.Transparent;
    Tween _fillMix = new(1), _strokeMix = new(1), _visible = new(1);
    (double, double, double, double, IslandLook) _built;
    int _zIndex;
    bool _dirty;

    sealed class Dot
    {
        public required Ellipse Shape;
        public required SolidColorBrush Brush;
        public Spring X = new(0, Springs.Open), Y = new(0, Springs.Open);
        public Tween Opacity = new(0);
        public bool Removing, Placed;
    }

    sealed class Sign
    {
        public required FrameworkElement Shape;           // a symbol or a letter, or the tick that draws itself
        public readonly ScaleTransform Scale = new();
        public IslandMark Mark = null!;
        public Tween Opacity = new(0), Pop = new(1), Drawn = new(1);      // one pop on arrival, then still
        public double X;                                  // of its centre, from the middle of the island
        public bool Removing;
    }

    public IslandSurface()
    {
        Width = Metrics.WindowWidth; Height = Metrics.WindowHeight;
        _outline = new ShapeVisual(_geometry, _fill, null);
        _stroke = new ShapeVisual(_geometry, null, new Pen(_strokeBrush, 2)) { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        _shine = new ShapeVisual(_geometry, Shine, null) { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        // half of each line falls outside the shape and is cut away: what is left hugs the edge from inside
        _lens = new ShapeVisual(_geometry, null, new Pen(Lens, 13)) { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        _rim = new ShapeVisual(_geometry, null, new Pen(Rim, 2.8)) { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        _dots.IsHitTestVisible = false;
        _circles = new DetachedLayer(View);

        _clipHost.Children.Add(_lens);
        _clipHost.Children.Add(_content);
        _clipHost.Children.Add(_shared);
        _clipHost.Children.Add(_dots);
        _beside.Width = 46; _beside.TextAlignment = TextAlignment.Center; _beside.FontSize = 15; _beside.Margin = default; _beside.Opacity = 0;
        _dots.Children.Add(_beside);
        _clipHost.Children.Add(_light);
        _clipHost.Children.Add(_stroke);
        _clipHost.Children.Add(_rim);
        _clipHost.Clip = _geometry;
        _glow = [new(_geometry, null, new Pen(_farGlow, 22)), new(_geometry, null, new Pen(_midGlow, 13)), new(_geometry, null, new Pen(_nearGlow, 6))];
        foreach (var ring in _glow)
        {
            ring.IsHitTestVisible = false;
            ring.Visibility = Visibility.Collapsed;
            _body.Children.Add(ring);
        }
        _body.Children.Add(_outline);
        _body.Children.Add(_shine);
        _body.Children.Add(_clipHost);
        _body.RenderTransform = new TransformGroup { Children = { _bodyScale, _bodyMove } };

        Children.Add(_circles);
        Children.Add(_body);
        Children.Add(_strip);
        ShapeBuilder.Build(_geometry, _w.Value, _h.Value, _r.Value, _s.Value, IslandLook.Pill);
    }

    /// Raised whenever something changed and Step must be called again.
    public event Action? FramesNeeded;
    public bool ReducedMotion { get; set; }

    public IslandState State => _state?.State ?? IslandState.Idle;
    public IslandLook Look => _state?.Look ?? IslandLook.Pill;
    public LiveActivity? Attached => _state?.Attached;
    /// When the shape last changed and when an alert last arrived: a click in flight was not meant for them.
    public long ShapeSince { get; private set; }
    public long AlertSince { get; private set; }
    public double BodyWidth => _w.Value;
    public double BodyHeight => _h.Value;
    public double TargetWidth => _w.Target;
    public double TargetHeight => _h.Target;
    public PanelView Panel => _panel ??= new PanelView(() => Wake());
    public DetachedLayer Circles => _circles;

    /// Where the body is drawn right now, in surface coordinates (swell included).
    public Rect BodyBounds
    {
        get
        {
            double w = Math.Max(1, _w.Value) * _swell.Value, h = Math.Max(1, _h.Value) * _swell.Value;
            return new Rect(Cx - w / 2, _top.Value, w, h);
        }
    }

    public Rect TargetBounds => new(Cx - _w.Target / 2, _top.Target, Math.Max(1, _w.Target), Math.Max(1, _h.Target));

    /// The outer circle lies past the side of its own opened card, so the way from where it was to the card
    /// still counts as on the island. Without this the card would close under a resting pointer and open again.
    public bool OnWayFromOuter(Point p) => State == IslandState.Expanded && Attached?.Side == CircleSide.Outer
        && _circles.OuterWas is { IsEmpty: false } was && new Rect(new Point(was.Left - 6, 0), new Point(Cx, was.Bottom + 6)).Contains(p);

    void Wake()
    {
        _dirty = true;
        FramesNeeded?.Invoke();
    }

    // ---------- views ----------

    FrameworkElement View(LiveActivity activity, ViewSlot slot)
    {
        if (_views.TryGetValue((activity, slot), out var view)) return view;
        view = null!;
        Log.Try($"view {activity.Id} {slot}", () => view = activity.CreateView(slot));
        view ??= new Border();
        _views[(activity, slot)] = view;
        return view;
    }

    IReadOnlyList<SharedElement> ElementsOf(LiveActivity activity)
    {
        if (_elements.TryGetValue(activity, out var list)) return list;
        list = Array.Empty<SharedElement>();
        Log.Try($"shared elements {activity.Id}", () => list = activity.SharedElements.ToArray());
        _elements[activity] = list;
        return list;
    }

    /// Builds and lays out the expanded view ahead of time so the first expand has no hitch.
    public void Preload(LiveActivity activity) => Log.Try($"preload {activity.Id}", () =>
    {
        ElementsOf(activity);
        var view = View(activity, ViewSlot.Expanded);
        if (view.Parent != null) return;
        var size = activity.ExpandedSize;
        view.Measure(size);
        view.Arrange(new Rect(size));
    });

    /// Drops everything cached for an activity that has been unregistered.
    public void Forget(LiveActivity activity)
    {
        _elements.Remove(activity);
        foreach (var key in _views.Keys.Where(k => k.Item1 == activity).ToList()) _views.Remove(key);
    }

    /// Takes a view that may still be fading out somewhere else, leaving a live picture of it behind
    /// so that the old place does not go blank half way through its fade.
    internal static void Borrow(FrameworkElement element)
    {
        if (element.Parent is Border { Opacity: > 0 } holder && element.ActualWidth > 0)
            holder.Child = new Border
            {
                Name = "ghost",
                Width = element.ActualWidth, Height = element.ActualHeight,
                HorizontalAlignment = element.HorizontalAlignment, VerticalAlignment = element.VerticalAlignment,
                Background = new VisualBrush(element) { Stretch = Stretch.None },
            };
        else Detach(element);
    }

    internal static void Detach(FrameworkElement element)
    {
        switch (element.Parent)
        {
            case Panel p: p.Children.Remove(element); break;
            case Decorator d: d.Child = null; break;
            case ContentControl c: c.Content = null; break;
        }
    }

    // ---------- apply ----------

    static bool IsAlert(IslandState s) => s is IslandState.AlertWide or IslandState.AlertExpanded;

    static Size Wanted(SurfaceState s)
    {
        var size = new Size(Metrics.CompactWidth, Metrics.CompactHeight);
        Log.Try("island size", () => size = s.State switch
        {
            IslandState.Compact => s.Attached?.CompactSize ?? size,
            IslandState.Expanded => s.Attached?.ExpandedSize ?? new Size(371, 160),
            IslandState.AlertWide => s.Alert?.Size ?? new Size(300, 36.67),
            IslandState.AlertExpanded => s.Alert?.Size ?? new Size(371, 84),
            IslandState.Panel => new Size(Metrics.PanelWidth, Math.Clamp(s.Page?.Height ?? 200, 200, 400)),
            _ => size,
        });
        return new Size(Math.Clamp(size.Width, 20, 600), Math.Clamp(size.Height, 4, 400));
    }

    public void Apply(SurfaceState s)
    {
        var previous = _state;
        bool first = previous == null;
        _state = s;

        var size = Metrics.BodySize(s.State, s.Look, Wanted(s));
        var (corner, shoulder) = Metrics.Radii(s.State, s.Look, size);
        double top = Metrics.Top(s.State, s.Look);

        bool alertIn = IsAlert(s.State) && !ReferenceEquals(s.Alert, previous?.Alert);
        bool shapeChanged = size.Width != _w.Target || size.Height != _h.Target || corner != _r.Target || shoulder != _s.Target || top != _top.Target;
        bool ownerChanged = previous != null && (previous.Attached != s.Attached || !ReferenceEquals(previous.Alert, s.Alert));

        if (shapeChanged && !first) ShapeSince = Environment.TickCount64;
        if (alertIn && !first) AlertSince = Environment.TickCount64;

        if (shapeChanged)
        {
            bool grows = size.Width * size.Height >= _w.Target * _h.Target;
            _config = alertIn ? Springs.Alert : grows ? Springs.Open : Springs.Close;
            _w.Config = _h.Config = _r.Config = _s.Config = _top.Config = _config;
            _w.Target = size.Width; _h.Target = size.Height; _r.Target = corner; _s.Target = shoulder; _top.Target = top;
        }
        else if (ownerChanged) _config = Springs.Open;

        // a second alert replacing a visible one bounces to draw the eye
        if (alertIn && previous != null && IsAlert(previous.State) && previous.Alert != null && !ReducedMotion) _h.Velocity += 220;

        if (alertIn && !first && !ReducedMotion && s.Alert?.Celebrate == true)
        {
            _h.Velocity += 320;
            Burst.From(this, new Rect((Width - size.Width) / 2, top, size.Width, size.Height));
        }

        bool snap = first || ReducedMotion;
        if (snap) { _w.Snap(size.Width); _h.Snap(size.Height); _r.Snap(corner); _s.Snap(shoulder); _top.Snap(top); }

        ApplyContent(s, size);

        bool carries = s.State is IslandState.Compact or IslandState.Expanded;
        var elements = carries && s.Attached != null ? ElementsOf(s.Attached) : Array.Empty<SharedElement>();
        _shared.Update(elements, s.State, s.Look, size, _w.Value, _config, snap);

        bool circles = s.State is IslandState.Compact or IslandState.Idle or IslandState.Expanded       // beside an open card too
            || s.State == IslandState.AlertExpanded && s.Alert?.KeepCircles == true;
        _circles.Narrow = _noted || s.State == IslandState.Expanded;
        _circles.Update(circles ? s.Right : null, circles ? s.Left : null, circles ? s.Outer : null, s.Look, snap);

        PlaceDots(snap);
        PlaceMarks();
        PlaceStrip();
        ApplyColours(s, first);

        if (s.State == IslandState.Hidden)
        {
            if (first) _visible.Snap(0); else if (_visible.Target != 0) _visible.Start(0, 0.15);
        }
        else
        {
            Visibility = Visibility.Visible;
            if (first) _visible.Snap(1); else if (_visible.Target != 1) _visible.Start(1, 0.12);
        }
        Wake();
    }

    void ApplyColours(SurfaceState s, bool first)
    {
        var fill = s.State == IslandState.Line && s.LineColour is { } line ? line : Body;
        _shine.Visibility = _lens.Visibility = _rim.Visibility =
            _glass && s.State != IslandState.Line ? Visibility.Visible : Visibility.Collapsed;
        if (fill != _fillTo)
        {
            // a large tinted pill would flash, so the tint waits until the shape has become a line
            bool toTint = fill != Body;
            _fillFrom = _fill.Color; _fillTo = fill; _fillMix.Snap(0); _fillMix.Start(1, toTint ? 0.2 : 0.08, toTint ? 0.14 : 0);
        }

        var glows = s.State is IslandState.Compact or IslandState.Expanded && s.Attached?.Glows == true;
        if (glows)
        {
            var colour = s.Attached!.Tint;
            _nearGlow.Color = Color.FromArgb(0x34, colour.R, colour.G, colour.B);
            _midGlow.Color = Color.FromArgb(0x1C, colour.R, colour.G, colour.B);
            _farGlow.Color = Color.FromArgb(0x10, colour.R, colour.G, colour.B);
        }
        foreach (var ring in _glow) ring.Visibility = glows ? Visibility.Visible : Visibility.Collapsed;

        var stroke = Color.FromArgb(0, 255, 255, 255);
        bool keyLine = false;
        Color tint = Colors.White;
        if (IsAlert(s.State) && s.Alert != null) { keyLine = s.Alert.ShowKeyLine; tint = s.Alert.Tint; }
        else if (s.State is IslandState.Compact or IslandState.Expanded && s.Attached != null)
        {
            Log.Try("key line", () => keyLine = s.Attached.ShowKeyLine);
            tint = s.Attached.Tint;
        }
        if (keyLine) stroke = Color.FromArgb(0x8C, tint.R, tint.G, tint.B);
        else if (s.State is IslandState.Expanded or IslandState.Panel or IslandState.AlertExpanded) stroke = Color.FromArgb(0x1F, 255, 255, 255);
        else if (s.State is IslandState.Idle or IslandState.Compact) stroke = Color.FromArgb(0x14, 255, 255, 255);

        if (stroke != _strokeTo)
        {
            // fade within one hue when one side is invisible
            var from = _strokeBrush.Color;
            if (from.A == 0) from = Color.FromArgb(0, stroke.R, stroke.G, stroke.B);
            var to = stroke.A == 0 ? Color.FromArgb(0, from.R, from.G, from.B) : stroke;
            _strokeFrom = from; _strokeTo = stroke; _strokeEnd = to; _strokeMix.Snap(0); _strokeMix.Start(1, 0.2);
        }

        if (first)
        {
            _fill.Color = _fillTo; _fillMix.Snap(1);
            _strokeBrush.Color = _strokeTo; _strokeEnd = _strokeTo; _strokeMix.Snap(1);
            _stroke.Visibility = _strokeTo.A == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    Color _strokeEnd = Colors.Transparent;

    void ApplyContent(SurfaceState s, Size size)
    {
        object? owner = null;
        string slot = "";
        switch (s.State)
        {
            case IslandState.Idle: owner = _clock; slot = "clock"; break;
            case IslandState.Compact: owner = s.Attached; slot = "compact"; break;
            case IslandState.Expanded: owner = s.Attached; slot = "expanded"; break;
            case IslandState.AlertWide: owner = s.Alert; slot = "wide"; break;
            case IslandState.AlertExpanded: owner = s.Alert; slot = "alert"; break;
            case IslandState.Panel: owner = Panel; slot = "panel"; break;
        }

        Layer? wanted = null;
        foreach (var layer in _layers)
        {
            if (ReferenceEquals(layer.Owner, owner) && layer.Slot == slot) wanted = layer;
            else if (!layer.Leaving) Leave(layer);
        }

        // if any of the panel is still on screen (also while fading out), a page change must cross-fade
        if (slot == "panel") Panel.Show(s.Page, wanted != null && !ReducedMotion);

        if (owner == null) return;

        var layerSize = slot == "panel" ? new Size(Metrics.PanelWidth, 400) : size;
        if (wanted == null)
        {
            wanted = Create(owner, slot, layerSize, s);
            _layers.Add(wanted);
            _content.Children.Add(wanted.Root);
            Enter(wanted, true);
        }
        else
        {
            if (wanted.Size != layerSize || wanted.Look != s.Look) Layout(wanted, layerSize, s.Look);
            if (wanted.Leaving) Enter(wanted, false);
        }
        Panel_SetZ(wanted.Root);
    }

    void Panel_SetZ(UIElement element) => System.Windows.Controls.Panel.SetZIndex(element, ++_zIndex);

    Layer Create(object owner, string slot, Size size, SurfaceState s)
    {
        var layer = new Layer { Owner = owner, Slot = slot, Root = new Grid(), Large = slot is "expanded" or "panel" or "alert" };
        layer.Root.RenderTransform = layer.Scale;

        switch (slot)
        {
            case "compact":
            {
                var activity = (LiveActivity)owner;
                layer.Root.Children.Add(Side(View(activity, ViewSlot.Leading), HorizontalAlignment.Left));
                layer.Root.Children.Add(Side(View(activity, ViewSlot.Trailing), HorizontalAlignment.Right));
                break;
            }
            case "expanded":
            {
                var view = View((LiveActivity)owner, ViewSlot.Expanded);
                Detach(view);
                layer.Root.Children.Add(view);
                CollectParts(layer, view);
                break;
            }
            case "wide":
            {
                var alert = (IslandAlert)owner;
                layer.Root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                layer.Root.ColumnDefinitions.Add(new ColumnDefinition());
                var leading = Build(alert, alert.Leading);
                var trailing = Build(alert, alert.Trailing);
                leading.VerticalAlignment = VerticalAlignment.Center;
                trailing.VerticalAlignment = VerticalAlignment.Center;
                var left = new Border { Child = leading, HorizontalAlignment = HorizontalAlignment.Left };
                var right = new Border { Child = trailing, HorizontalAlignment = HorizontalAlignment.Right };
                Grid.SetColumn(right, 1);
                layer.Root.Children.Add(left);
                layer.Root.Children.Add(right);
                break;
            }
            case "alert":
            {
                var alert = (IslandAlert)owner;
                var view = Build(alert, alert.Expanded);
                layer.Root.Children.Add(view);
                CollectParts(layer, view);
                break;
            }
            case "clock":
                Detach(_clock);
                layer.Root.Children.Add(_clock);
                break;
            case "panel":
                Detach(Panel);
                layer.Root.Children.Add(Panel);
                break;
        }
        if (slot is "compact" or "wide")
        {
            int sign = 1;
            foreach (var side in layer.Root.Children.OfType<Border>())
            {
                var move = new TranslateTransform();
                side.RenderTransform = move;
                layer.Edges.Add((move, sign));
                sign = -1;
            }
        }
        Layout(layer, size, s.Look);
        return layer;
    }

    static FrameworkElement Build(IslandAlert alert, Func<FrameworkElement>? factory)
    {
        FrameworkElement? view = null;
        if (factory != null) Log.Try($"alert view {alert.Key}", () => view = factory());
        view ??= new Border();
        Borrow(view);
        return view;
    }

    static Border Side(FrameworkElement view, HorizontalAlignment side)
    {
        Detach(view);
        return new Border { Child = view, HorizontalAlignment = side };
    }

    static void Layout(Layer layer, Size size, IslandLook look)
    {
        layer.Size = size; layer.Look = look;
        var root = layer.Root;
        root.Width = size.Width; root.Height = size.Height;
        SetLeft(root, -size.Width / 2);
        SetTop(root, 0);
        layer.Scale.CenterX = size.Width / 2;
        layer.Scale.CenterY = layer.Large ? 0 : size.Height / 2;

        if (layer.Slot == "compact")
        {
            // the middle stays as wide as the empty island; that gap is what reads as an iPhone
            double idle = Metrics.BodySize(IslandState.Idle, look, size).Width;
            double side = Math.Max(36, (size.Width - idle) / 2);
            foreach (var border in root.Children.OfType<Border>())
            {
                border.Width = side;
                if (border.Child is FrameworkElement child)
                {
                    child.HorizontalAlignment = HorizontalAlignment.Center;
                    child.VerticalAlignment = VerticalAlignment.Center;
                }
            }
        }
        else if (layer.Slot == "wide" && root.Children.Count == 2)
        {
            double pad = look == IslandLook.Pill ? 14 : 16;
            ((FrameworkElement)root.Children[0]).Margin = new Thickness(pad, 0, 0, 0);
            ((FrameworkElement)root.Children[1]).Margin = new Thickness(10, 0, pad, 0);
        }
    }

    static void CollectParts(Layer layer, FrameworkElement view)
    {
        if (view is Panel panel && panel.Children.Count > 0)
        {
            foreach (var child in panel.Children.OfType<FrameworkElement>())
                layer.Parts.Add(NewPart(child, Stagger.GetGroup(child)));
        }
        else layer.Parts.Add(NewPart(view, 0));
    }

    static Part NewPart(FrameworkElement element, int group) => new() { Element = element, Group = Math.Clamp(group, 0, 8) };

    void Enter(Layer layer, bool fresh)
    {
        layer.Leaving = false;
        if (ReducedMotion)
        {
            layer.Opacity.Start(1, 0.12);
            layer.BlurRadius.Snap(0); layer.Mix.Snap(1); layer.ScaleFrom = 1;
            foreach (var part in layer.Parts) part.In.Snap(1);
            return;
        }

        if (fresh)
        {
            foreach (var part in layer.Parts) Capture(part);
            if (layer.Large)
            {
                layer.Opacity.Snap(1);
                layer.BlurRadius.Snap(5); layer.BlurRadius.Start(0, 0.22, 0.03);
                layer.Mix.Snap(1);
                foreach (var part in layer.Parts) { part.In.Snap(0); part.In.Start(1, 0.22, 0.03 + 0.02 * part.Group); }
                if (layer.Parts.Count == 0) { layer.Opacity.Snap(0); layer.Opacity.Start(1, 0.22, 0.03); }
            }
            else
            {
                layer.Opacity.Snap(0); layer.Opacity.Start(1, 0.16, 0.09);
                layer.BlurRadius.Snap(0);
                layer.ScaleFrom = 0.9; layer.Mix.Snap(0); layer.Mix.Start(1, 0.16, 0.09);
            }
            Show(layer);
        }
        else
        {
            // reversing half way: carry on from exactly what is on screen
            layer.Opacity.Start(1, 0.14);
            layer.BlurRadius.Start(0, 0.14);
            layer.ScaleFrom = layer.ScaleNow; layer.Mix.Snap(0); layer.Mix.Start(1, 0.16);
            foreach (var part in layer.Parts) if (part.In.Value < 1) part.In.Start(1, 0.14);
        }
    }

    void Leave(Layer layer)
    {
        layer.Leaving = true;
        layer.Opacity.Start(0, 0.12);
        foreach (var part in layer.Parts) part.In.Snap(part.In.Value);
        layer.ScaleFrom = layer.ScaleNow; layer.Mix.Snap(0); layer.Mix.Start(1, 0.12);
        layer.BlurRadius.Snap(0);      // what leaves only fades: blurring it cost more than it showed
    }

    static void Capture(Part part)
    {
        part.BaseOpacity = part.SetOpacity = part.Element.Opacity;
        part.BaseTransform = part.SetTransform = part.Element.RenderTransform ?? Transform.Identity;
    }

    static void Restore(Part part)
    {
        if (part.Element.Opacity == part.SetOpacity) part.Element.Opacity = part.BaseOpacity;
        if (ReferenceEquals(part.Element.RenderTransform, part.SetTransform)) part.Element.RenderTransform = part.BaseTransform;
    }

    static void ShowPart(Part part)
    {
        var e = part.Element;
        // if the feature changed these while we were animating, its value is the new base
        if (e.Opacity != part.SetOpacity) part.BaseOpacity = e.Opacity;
        if (!ReferenceEquals(e.RenderTransform, part.SetTransform)) part.BaseTransform = e.RenderTransform;
        double p = part.In.Value;
        part.SetOpacity = part.BaseOpacity * p;
        e.Opacity = part.SetOpacity;
        if (p >= 1) part.SetTransform = part.BaseTransform;
        else
        {
            part.Rise.Y = -6 * (1 - p);
            if (!ReferenceEquals(part.SetTransform, part.Rise) && part.SetTransform is not TransformGroup)
                part.SetTransform = part.BaseTransform == Transform.Identity ? part.Rise : new TransformGroup { Children = { part.BaseTransform, part.Rise } };
        }
        if (!ReferenceEquals(e.RenderTransform, part.SetTransform)) e.RenderTransform = part.SetTransform;
    }

    void Show(Layer layer)
    {
        foreach (var part in layer.Parts) ShowPart(part);

        // side content stays against the edges of the shape while it grows or shrinks, like the shared elements
        if (layer.Edges.Count > 0)
        {
            double offset = Math.Min((layer.Size.Width - _w.Value) / 2, Math.Max(0, (layer.Size.Width - 110) / 2));
            foreach (var (move, sign) in layer.Edges) move.X = offset * sign;
        }

        double ratio = layer.Large ? Math.Clamp(_w.Value / Math.Max(1, layer.Size.Width), 0.5, 1.03) : 1;
        double scale = layer.Leaving
            ? layer.ScaleFrom * (1 - 0.04 * layer.Mix.Value)
            : layer.ScaleFrom + (ratio - layer.ScaleFrom) * layer.Mix.Value;
        if (ReducedMotion) scale = 1;
        if (!layer.Leaving && !layer.Mix.IsMoving) layer.ScaleFrom = ratio;
        layer.ScaleNow = scale;
        layer.Scale.ScaleX = layer.Scale.ScaleY = scale;
        layer.Root.Opacity = layer.Opacity.Value;
        layer.Root.IsHitTestVisible = !layer.Leaving;

        double blur = layer.BlurRadius.Value;
        if (blur > 0.05)
        {
            layer.Blur ??= new BlurEffect { RenderingBias = RenderingBias.Performance, KernelType = KernelType.Gaussian };
            layer.Blur.Radius = blur;
            if (layer.Root.Effect != layer.Blur) layer.Root.Effect = layer.Blur;
        }
        else if (layer.Root.Effect != null) layer.Root.Effect = null;
    }

    void Remove(Layer layer)
    {
        foreach (var part in layer.Parts) Restore(part);
        foreach (var border in layer.Root.Children.OfType<Border>()) border.Child = null;
        layer.Root.Children.Clear();
        layer.Root.Effect = null;
        _content.Children.Remove(layer.Root);
        _layers.Remove(layer);
    }

    // ---------- swell, dots ----------

    public void SetSwell(double scale)
    {
        if (ReducedMotion) scale = 1;
        if (_swell.Target == scale) return;
        _swell.Target = scale;
        Wake();
    }

    public void SetCircleHover(LiveActivity? activity)
    {
        if (_circles.SetHover(activity)) Wake();
    }

    /// The downward kick given to the swell, so that even a click too quick to see the pressed size dips.
    const double PressKick = 1.4;

    /// A press on the body (not on a circle), in surface coordinates: it dips and lights up from that point.
    public void Press(Point p)
    {
        if (ReducedMotion) return;
        // an open panel or an alert does not swell, so it does not dip either
        if (State is IslandState.Idle or IslandState.Compact or IslandState.Expanded)
            _swell.Velocity = Math.Min(_swell.Velocity, -PressKick);      // set, not added: quick clicks do not pile up
        _light.Press(new Point((p.X - Cx) / _swell.Value, (p.Y - _top.Value) / _swell.Value));
        Wake();
    }

    /// The circle that is held down, or null.
    public void SetCirclePressed(LiveActivity? activity)
    {
        if (_circles.SetPressed(ReducedMotion ? null : activity)) Wake();
    }

    internal PressLight Light => _light;

    public void SetPages(IReadOnlyList<PanelPage> pages)
    {
        Panel.SetPages(pages);
        Wake();
    }

    public void SetIndicators(IReadOnlyDictionary<string, Color> wanted)
    {
        foreach (var (key, dot) in _indicators)
            if (!wanted.ContainsKey(key) && !dot.Removing) { dot.Removing = true; dot.Opacity.Start(0, 0.2); }
        foreach (var (key, colour) in wanted)
        {
            if (!_indicators.TryGetValue(key, out var dot))
            {
                var brush = new SolidColorBrush(colour);
                dot = new Dot { Brush = brush, Shape = new Ellipse { Width = 6, Height = 6, Fill = brush, Opacity = 0 } };
                _indicators[key] = dot;
                _dots.Children.Add(dot.Shape);
            }
            dot.Brush.Color = colour;
            dot.Removing = false;
        }
        PlaceDots(false);
        PlaceMarks();           // with dots in the left corner the second mark moves to the other side
        Wake();
    }

    /// Where the dots are headed, from the middle of the island.
    internal IReadOnlyDictionary<string, Point> DotSpots =>
        _indicators.Where(d => !d.Value.Removing).ToDictionary(d => d.Key, d => new Point(d.Value.X.Target, d.Value.Y.Target));

    /// Top to bottom: microphone, camera, location, then anything else.
    static int DotOrder(string key) => key switch { "mic" => 0, "camera" => 1, "location" => 2, _ => 3 };

    void PlaceDots(bool snap)
    {
        if (_indicators.Count == 0 || _state == null) return;
        bool shown = _state.State is IslandState.Idle or IslandState.Compact or IslandState.Expanded;
        var live = _indicators.Keys.Where(k => !_indicators[k].Removing).OrderBy(DotOrder).ThenBy(k => k, StringComparer.Ordinal).ToList();
        for (int index = 0; index < live.Count; index++)
        {
            var key = live[index];
            var dot = _indicators[key];
            double step = index - (live.Count - 1) / 2.0;       // from the middle of the stack
            // a column in the left corner; an open card has its own things there, so a row at its top
            double x = _state.State == IslandState.Expanded ? 10 * step
                : TimeBeside ? -_w.Target / 2 + 9
                : -Metrics.BodySize(IslandState.Idle, _state.Look, default).Width / 2 + 12;
            double y = _state.State == IslandState.Expanded ? 9 : _h.Target / 2 + 9 * step;
            dot.X.Config = dot.Y.Config = _config;
            dot.X.Target = x; dot.Y.Target = y;
            if (snap || !dot.Placed) { dot.X.Snap(x); dot.Y.Snap(y); dot.Placed = true; }
            double opacity = shown ? 1 : 0;
            if (dot.Opacity.Target != opacity) dot.Opacity.Start(opacity, 0.2);
        }
    }

    // ---------- marks ----------

    public void SetMarks(IReadOnlyDictionary<string, IslandMark> wanted)
    {
        foreach (var (key, sign) in _marks)
            if (!wanted.ContainsKey(key) && !sign.Removing) { sign.Removing = true; sign.Opacity.Start(0, 0.2); }
        foreach (var (key, mark) in wanted)
        {
            if (!_marks.TryGetValue(key, out var sign) || sign.Removing)
            {
                if (sign != null) _dots.Children.Remove(sign.Shape);
                FrameworkElement shape;
                if (mark.Text == TickArt.Glyph) shape = new TickSign { Width = 16, Height = 16 };
                else
                {
                    var text = IsSymbol(mark) ? Theme.Icon(mark.Text, 13) : Theme.Text(mark.Text, 14, FontWeights.Bold);
                    if (!IsSymbol(mark)) (text.FontFamily, text.FontWeight) = (Theme.Display, FontWeights.SemiBold);     // the clock's own face
                    text.TextAlignment = TextAlignment.Center;
                    text.Width = 16; text.Height = IsSymbol(mark) ? 13 : 19;
                    shape = text;
                }
                shape.Opacity = 0;
                sign = _marks[key] = new Sign { Shape = shape };
                if (shape is TickSign) sign.Drawn.Snap(ReducedMotion ? 1 : 0);      // drawn once it can be seen
                shape.RenderTransformOrigin = new Point(0.5, 0.5);
                shape.RenderTransform = sign.Scale;
                sign.Pop.Snap(ReducedMotion ? 1 : 0.4); sign.Pop.Start(1, 0.25);
                _dots.Children.Add(shape);
            }
            sign.Mark = mark;
            var colour = new SolidColorBrush(mark.Color);
            if (sign.Shape is TextBlock letters) letters.Foreground = colour;
            else if (sign.Shape is TickSign tick) { tick.Brush = colour; tick.Progress = sign.Drawn.Value; }
        }
        PlaceMarks();
        Wake();
    }

    /// How far the tick mark with this key has drawn itself; -1 without one.
    internal double TickDrawn(string key) => _marks.TryGetValue(key, out var sign) ? sign.Drawn.Value : -1;

    static bool IsSymbol(IslandMark mark) => mark.Text.Length > 0 && mark.Text[0] >= '\uE000';

    /// Left of the time (the dots have the right side). The same spots are free in the middle of a busy island.
    void PlaceMarks()
    {
        if (_state == null) return;
        bool shown = _state.State is IslandState.Idle or IslandState.Compact;
        bool time = TimeBeside, dots = _indicators.Values.Any(d => !d.Removing);
        // what is fading out stays where it was: the size to come belongs to the card, not to the pill
        if (time) { SetLeft(_beside, BesideX - 23); SetTop(_beside, (_h.Target - 21) / 2); }
        if (_besideShown.Target != (time ? 1 : 0)) _besideShown.Start(time ? 1 : 0, 0.2);
        int index = 0;
        foreach (var (_, sign) in _marks.Where(m => !m.Value.Removing)
                     .OrderBy(m => m.Value.Mark.Rank).ThenBy(m => m.Key, StringComparer.Ordinal))
        {
            bool fits = shown && index < 2;
            // beside the time they stand just after it
            // the dots have the left corner, so beside them the second mark goes right of the clock
            sign.X = time ? -30 + 16 * index : dots && index > 0 ? 34 : -34 - 16 * index;
            index++;
            SetLeft(sign.Shape, sign.X - 8);
            if (shown) SetTop(sign.Shape, (_h.Target - sign.Shape.Height) / 2);
            double opacity = fits ? 1 : 0;
            if (sign.Opacity.Target != opacity) sign.Opacity.Start(opacity, 0.2);
            if (fits && sign.Shape is TickSign && sign.Drawn.Target != 1) sign.Drawn.Start(1, TickArt.Seconds);
        }
    }

    bool TimeBeside => _state is { State: IslandState.Compact, Attached.ShowsTime: true };

    /// What a press on the time does.
    public Action? TimeClicked { get; set; }

    public Action? TimeAt(Point p)
    {
        if (!TimeBeside) return null;
        double x = p.X - Cx, y = p.Y - _top.Value;
        return y >= 0 && y <= _h.Target && Math.Abs(x - BesideX) <= 23 ? TimeClicked : null;
    }

    // ---------- the capsule beside the island ----------

    /// Null puts it away.
    public void SetBeside(SideNote? note)
    {
        if (note != null) _strip.Show(note, _stripShown.Value == 0 || ReducedMotion, ReducedMotion);
        _noted = note != null;
        // the pill draws back in so that the message has its place, and may come out again afterwards
        if (_state is { } now && _circles.Narrow != (_noted || now.State == IslandState.Expanded)) Apply(now);
        PlaceStrip();
        Wake();
    }

    public bool BesideShowing => _stripShown.Target > 0;
    internal double TimeTop => GetTop(_beside);

    /// Past the right edge of everything that stands there, so it covers nothing.
    void PlaceStrip()
    {
        double edge = _w.Value * _swell.Value / 2 + (_circles.HasRight ? Metrics.DetachedGap + Metrics.DetachedSize + _circles.RightExtra : 0);
        // the panel, or an open card with a circle beside it, leaves no room: better nothing than something covered
        bool fits = _state?.State != IslandState.Panel && Cx + _w.Target / 2 + (edge - _w.Value * _swell.Value / 2) + 8 + _strip.Width <= Width;
        double shown = _noted && fits ? 1 : 0;
        if (_stripShown.Target != shown) _stripShown.Start(shown, shown == 0 ? 0.25 : 0.1);
        SetLeft(_strip, Cx + edge + 8);
        SetTop(_strip, _top.Value + (Metrics.CompactHeight - _strip.Height) / 2);
    }

    /// The click of the mark at this point of the surface, if one that takes a click is showing there.
    public Action? MarkAt(Point p, double slack = 0) => SignAt(p, slack)?.Mark.Clicked;

    /// A mark here that waits for a click keeps the island solid over Chrome; one that only lingers does not.
    public bool MarkHolds(Point p, double slack) => SignAt(p, slack) is { Mark.FadesOverChrome: false };

    Sign? SignAt(Point p, double slack)
    {
        if (_state?.State is not (IslandState.Idle or IslandState.Compact)) return null;
        double x = p.X - Cx, y = p.Y - _top.Value;
        if (y < -slack || y > _h.Target + slack) return null;
        // signs beside the clock live in the middle of the island: what is further out belongs to someone else
        if (!TimeBeside && Math.Abs(x) > Metrics.BodySize(IslandState.Idle, _state.Look, default).Width / 2 + slack) return null;
        // the nearest sign takes the press, whether or not it answers one: the zones of neighbours overlap
        Sign? near = null;
        foreach (var sign in _marks.Values)
            if (!sign.Removing && sign.Opacity.Target > 0 && (near == null || Math.Abs(x - sign.X) < Math.Abs(x - near.X))) near = sign;
        if (near?.Mark.Clicked == null) return null;
        // it reaches further away from the time than towards it
        double away = TimeBeside || near.X > 0 ? x - near.X : near.X - x;
        return away <= ReachAway + slack && away >= -(ReachNear + slack) ? near : null;
    }

    const double ReachAway = 24, ReachNear = 13;

    bool StepMarks(double dt)
    {
        bool moving = false;
        List<string>? gone = null;
        moving |= _besideShown.Step(dt);
        _beside.Opacity = _besideShown.Value;
        moving |= _stripShown.Step(dt);
        moving |= _strip.Step(dt);
        _strip.Opacity = _stripShown.Value;
        PlaceStrip();
        foreach (var (key, sign) in _marks)
        {
            moving |= sign.Opacity.Step(dt);
            moving |= sign.Pop.Step(dt);
            moving |= sign.Drawn.Step(dt);
            if (sign.Shape is TickSign tick) tick.Progress = sign.Drawn.Value;
            sign.Shape.Opacity = sign.Opacity.Value;
            sign.Scale.ScaleX = sign.Scale.ScaleY = sign.Pop.Value;
            if (sign.Removing && !sign.Opacity.IsMoving) (gone ??= new()).Add(key);
        }
        if (gone != null)
            foreach (var key in gone) { _dots.Children.Remove(_marks[key].Shape); _marks.Remove(key); }
        return moving;
    }

    // ---------- stepping ----------

    /// Advances every animation. Returns true while anything is still moving.
    public bool Step(double dt)
    {
        _dirty = false;
        if (_state == null) return false;
        bool moving = false;

        moving |= _w.Step(dt);
        moving |= _h.Step(dt);
        moving |= _r.Step(dt);
        moving |= _s.Step(dt);
        moving |= _top.Step(dt);
        moving |= _swell.Step(dt, 0.001);

        var built = (Math.Max(1, _w.Value), Math.Max(1, _h.Value), _r.Value, _s.Value, _state.Look);
        if (built != _built)
        {
            _built = built;
            ShapeBuilder.Build(_geometry, built.Item1, built.Item2, built.Item3, built.Item4, built.Item5);
        }
        _bodyScale.ScaleX = _bodyScale.ScaleY = _swell.Value;
        _bodyMove.Y = _top.Value;
        if (ReducedMotion) _light.Stop();
        moving |= _light.Step(dt, _w.Value, _h.Value);

        for (int i = _layers.Count - 1; i >= 0; i--)
        {
            var layer = _layers[i];
            moving |= layer.Opacity.Step(dt);
            moving |= layer.BlurRadius.Step(dt);
            moving |= layer.Mix.Step(dt);
            foreach (var part in layer.Parts) moving |= part.In.Step(dt);
            if (layer.Leaving && !layer.Opacity.IsMoving) Remove(layer);
            else Show(layer);
        }

        if (_panel != null) moving |= _panel.Step(dt);
        moving |= _shared.Step(dt);
        moving |= _circles.Step(dt, _w.Value * _swell.Value);
        moving |= StepDots(dt);
        moving |= StepMarks(dt);

        if (_fillMix.IsMoving)
        {
            moving |= _fillMix.Step(dt);
            _fill.Color = Mix(_fillFrom, _fillTo, _fillMix.Value);
        }
        if (_strokeMix.IsMoving)
        {
            _stroke.Visibility = Visibility.Visible;
            moving |= _strokeMix.Step(dt);
            _strokeBrush.Color = Mix(_strokeFrom, _strokeEnd, _strokeMix.Value);
            if (!_strokeMix.IsMoving && _strokeTo.A == 0) _stroke.Visibility = Visibility.Collapsed;
        }

        moving |= _visible.Step(dt);
        Opacity = _visible.Value;
        if (!moving && _state.State == IslandState.Hidden) Visibility = Visibility.Hidden;

        return moving || _dirty;
    }

    bool StepDots(double dt)
    {
        bool moving = false;
        List<string>? gone = null;
        foreach (var (key, dot) in _indicators)
        {
            moving |= dot.X.Step(dt);
            moving |= dot.Y.Step(dt);
            moving |= dot.Opacity.Step(dt);
            dot.Shape.Opacity = dot.Opacity.Value;
            SetLeft(dot.Shape, dot.X.Value - 3);
            SetTop(dot.Shape, dot.Y.Value - 3);
            if (dot.Removing && !dot.Opacity.IsMoving) (gone ??= new()).Add(key);
        }
        if (gone != null)
            foreach (var key in gone) { _dots.Children.Remove(_indicators[key].Shape); _indicators.Remove(key); }
        return moving;
    }

    static Color Mix(Color a, Color b, double t) => Color.FromArgb(
        (byte)Math.Round(a.A + (b.A - a.A) * t), (byte)Math.Round(a.R + (b.R - a.R) * t),
        (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));

    /// Runs every animation to its end (snapshots).
    public void Settle()
    {
        for (int i = 0; i < 600 && Step(1.0 / 60); i++) { }
    }
}
