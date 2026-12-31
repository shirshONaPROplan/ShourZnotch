using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace ShourZnotch.Core;

/// The small circles beside a compact island: second activity on the right, third on the left,
/// and outside that one the circle of an Outer activity.
/// They start hidden behind the body edge and spring out to their gap. Coordinates: the surface's.
sealed class DetachedLayer : Canvas
{
    sealed class Face
    {
        public required LiveActivity Activity;
        public required Border Host;
        public Tween Opacity = new(0);
    }

    sealed class Circle
    {
        public required int Side;                        // +1 right, -1 left
        public readonly Grid Root = new();
        public readonly Grid Faces = new();
        public Spring Wide = new(0, Springs.Detach);      // how much longer than a circle
        public readonly Rectangle Back = new() { Fill = Theme.Black, Stroke = Theme.Freeze(Color.FromArgb(0x14, 255, 255, 255)), StrokeThickness = 1 };
        public readonly ScaleTransform Scale = new(0.6, 0.6);
        public readonly List<Face> Content = new();
        public Spring Offset = new(-20, Springs.Detach), Size = new(0.6, Springs.Detach), Hover = new(1, Springs.Swell);
        public Tween Opacity = new(0);
        public LiveActivity? Shown;
        public double Diameter = Metrics.DetachedSize, Top = Metrics.PillTop;
    }

    const double Cx = Metrics.WindowWidth / 2;
    readonly Func<LiveActivity, ViewSlot, FrameworkElement> _view;
    readonly Circle _right = new() { Side = 1 }, _left = new() { Side = -1 }, _outer = new() { Side = -1 };
    double _bodyWidth = 126;

    public DetachedLayer(Func<LiveActivity, ViewSlot, FrameworkElement> view)
    {
        _view = view;
        // the outer one first: it comes out from underneath the others
        foreach (var c in new[] { _outer, _right, _left })
        {
            c.Root.Children.Add(c.Back);
            c.Root.Children.Add(c.Faces);
            c.Root.RenderTransform = c.Scale;
            c.Root.RenderTransformOrigin = new Point(0.5, 0.5);
            c.Root.Visibility = Visibility.Collapsed;
            c.Root.Cursor = System.Windows.Input.Cursors.Hand;
            Children.Add(c.Root);
        }
    }

    static readonly Brush Black = Theme.Black, Rim = Theme.Freeze(Color.FromArgb(0x14, 255, 255, 255));
    static readonly Brush Pane = Theme.Freeze(Color.FromArgb(0x74, 0x1C, 0x2A, 0x2E));

    public bool Glass
    {
        set
        {
            foreach (var c in new[] { _right, _left, _outer }) { c.Back.Fill = value ? Pane : Black; c.Back.Stroke = value ? IslandSurface.Rim : Rim; c.Back.StrokeThickness = value ? 1.4 : 1; }
        }
    }

    /// How much room the right one takes beyond a circle.
    public double RightExtra => Math.Max(0, _right.Wide.Target);

    /// Something else needs the room on the right (an open card, a message beside the island): stay a circle.
    public bool Narrow;

    /// Something stands in the circle to the right of the body.
    public bool HasRight => _right.Shown != null;

    /// Where the outer circle was when it was last put away (surface coordinates).
    public Rect OuterWas { get; private set; } = Rect.Empty;

    public void Update(LiveActivity? right, LiveActivity? left, LiveActivity? outer, IslandLook look, bool snap)
    {
        if (outer == null && _outer.Shown != null)
            OuterWas = new Rect(Cx - _bodyWidth / 2 - _outer.Offset.Value - _outer.Diameter / 2, _outer.Top, _outer.Diameter, _outer.Diameter);
        Set(_right, right, look, snap);
        Set(_left, left, look, snap);
        Set(_outer, outer, look, snap, left != null ? 1 : 0);
    }

    /// inside: how many circles sit between this one and the body.
    void Set(Circle c, LiveActivity? activity, IslandLook look, bool snap, int inside = 0)
    {
        double d = look == IslandLook.Pill ? Metrics.DetachedSize : Metrics.DetachedSizeNotch;
        c.Top = look == IslandLook.Pill ? Metrics.PillTop : Metrics.DetachedTopNotch;
        if (c.Diameter != d || double.IsNaN(c.Root.Width))
        {
            c.Diameter = d;
            c.Root.Width = c.Root.Height = d;
            c.Back.RadiusX = c.Back.RadiusY = d / 2;
        }

        if (activity != null && activity != c.Shown) SetFace(c, activity);
        c.Shown = activity;

        if (activity != null && activity.Title.Length > 0)
            System.Windows.Automation.AutomationProperties.SetName(c.Root, activity.Title);

        double offset = activity != null ? Metrics.DetachedGap + d / 2 + inside * (d + Metrics.DetachedGap) : -d / 2 - 1;
        double size = activity != null ? 1 : 0.6;
        double opacity = activity != null ? 1 : 0;
        if (activity != null && c.Root.Visibility != Visibility.Visible)
        {
            // start tucked inside the body edge
            c.Offset.Snap(-d / 2 - 1); c.Size.Snap(0.6); c.Opacity.Snap(0);
            c.Root.Visibility = Visibility.Visible;
        }
        c.Offset.Target = offset; c.Size.Target = size;
        // only the right one has the room, and it grows away from the island
        c.Wide.Target = c == _right && activity != null && !Narrow ? Math.Max(0, activity.CircleWidth - d) : 0;
        if (c.Opacity.Target != opacity) c.Opacity.Start(opacity, activity != null ? 0.12 : 0.18);
        if (snap)
        {
            c.Offset.Snap(offset); c.Size.Snap(size); c.Opacity.Snap(opacity); c.Wide.Snap(c.Wide.Target);
            foreach (var f in c.Content) f.Opacity.Snap(f.Opacity.Target);
            if (activity == null) c.Root.Visibility = Visibility.Collapsed;
        }
        Place(c);
    }

    void SetFace(Circle c, LiveActivity activity)
    {
        foreach (var f in c.Content) f.Opacity.Start(0, 0.12);
        var view = _view(activity, ViewSlot.Minimal);
        var face = c.Content.Find(f => f.Activity == activity);
        if (face == null)
        {
            face = new Face { Activity = activity, Host = new Border() };
            c.Content.Add(face);
            c.Faces.Children.Add(face.Host);
        }
        if (!ReferenceEquals(face.Host.Child, view))
        {
            // the one view of this activity may still be fading out in the other circle
            IslandSurface.Borrow(view);
            view.HorizontalAlignment = HorizontalAlignment.Center;
            view.VerticalAlignment = VerticalAlignment.Center;
            face.Host.Child = view;
        }
        face.Opacity.Start(1, 0.16);
        // nothing to cross-fade with if the circle was hidden
        if (c.Root.Visibility != Visibility.Visible) face.Opacity.Snap(1);
    }

    public bool Step(double dt, double bodyWidth)
    {
        _bodyWidth = bodyWidth;
        bool moving = false;
        moving |= Step(_right, dt);
        moving |= Step(_left, dt);
        moving |= Step(_outer, dt);
        return moving;
    }

    bool Step(Circle c, double dt)
    {
        if (c.Root.Visibility != Visibility.Visible) return false;
        bool moving = false;
        moving |= c.Offset.Step(dt);
        moving |= c.Size.Step(dt, 0.001);
        moving |= c.Hover.Step(dt, 0.001);
        moving |= c.Opacity.Step(dt);
        moving |= c.Wide.Step(dt);
        for (int i = c.Content.Count - 1; i >= 0; i--)
        {
            var f = c.Content[i];
            moving |= f.Opacity.Step(dt);
            f.Host.Opacity = f.Opacity.Value;
            if (f.Opacity.Target == 0 && !f.Opacity.IsMoving) DropFace(c, i);
        }
        Place(c);
        if (c.Shown == null && !moving)
        {
            c.Root.Visibility = Visibility.Collapsed;
            for (int i = c.Content.Count - 1; i >= 0; i--) DropFace(c, i);
        }
        return moving;
    }

    static void DropFace(Circle c, int index)
    {
        var f = c.Content[index];
        f.Host.Child = null;
        c.Faces.Children.Remove(f.Host);
        c.Content.RemoveAt(index);
    }

    void Place(Circle c)
    {
        double centre = Cx + c.Side * (_bodyWidth / 2 + c.Offset.Value);
        SetLeft(c.Root, centre - c.Diameter / 2);
        double wide = Math.Max(0, c.Wide.Value);
        c.Root.Width = c.Diameter + wide;
        c.Faces.Clip = new RectangleGeometry(new Rect(0, 0, c.Root.Width, c.Diameter), c.Diameter / 2, c.Diameter / 2);
        // the end nearest the island stays put when the pointer swells or presses it
        c.Root.RenderTransformOrigin = new Point(c.Diameter / 2 / c.Root.Width, 0.5);
        SetTop(c.Root, c.Top);
        c.Scale.ScaleX = c.Scale.ScaleY = Math.Max(0.05, c.Size.Value * c.Hover.Value);
        c.Root.Opacity = c.Opacity.Value;
        foreach (var f in c.Content) f.Host.Opacity = f.Opacity.Value;
    }

    /// The activity whose circle is under the point (surface coordinates), or null.
    public LiveActivity? Hit(Point point, double slack = 1)
    {
        // the outer one last: the others are drawn over it
        foreach (var c in new[] { _right, _left, _outer })
        {
            if (c.Shown == null || c.Root.Visibility != Visibility.Visible) continue;
            var centre = new Point(Cx + c.Side * (_bodyWidth / 2 + c.Offset.Value), c.Top + c.Diameter / 2);
            // a pill is the circle drawn out: anything within a radius of its middle line
            double along = Math.Clamp(point.X, centre.X, centre.X + Math.Max(0, c.Wide.Value));
            if ((point - new Point(along, centre.Y)).Length <= c.Diameter / 2 + slack) return c.Shown;
        }
        return null;
    }

    LiveActivity? _over, _down;
    /// The downward kick on a press, so that a quick click on a circle dips too.
    const double PressKick = 2;

    /// Swells one circle under the pointer. Returns true if anything changed.
    public bool SetHover(LiveActivity? activity)
    {
        _over = activity;
        return Aim();
    }

    /// Dips the circle that is held down; null lets go. Returns true if anything changed.
    public bool SetPressed(LiveActivity? activity)
    {
        bool anew = activity != null && activity != _down;
        _down = activity;
        if (anew)
            foreach (var c in new[] { _right, _left, _outer })
                if (c.Shown == activity) c.Hover.Velocity = Math.Min(c.Hover.Velocity, -PressKick);
        return Aim() || anew;
    }

    bool Aim()
    {
        bool changed = false;
        foreach (var c in new[] { _right, _left, _outer })
        {
            double target = c.Shown == null ? 1 : c.Shown == _down ? 0.92 : c.Shown == _over ? 1.08 : 1;
            if (c.Hover.Target != target) { c.Hover.Target = target; changed = true; }
        }
        return changed;
    }

    /// How far the circle of this activity is swollen or dipped right now; 1 without one.
    internal double Swell(LiveActivity activity)
    {
        foreach (var c in new[] { _right, _left, _outer })
            if (c.Shown == activity) return c.Hover.Value;
        return 1;
    }
}
