using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ShourZnotch.Core;

/// The single live visuals that travel between states. Its origin is the body's top centre.
/// Positions are springs with the same config as the body, so an element never slides out of the shape.
sealed class SharedLayer : Canvas
{
    sealed class Item
    {
        public required SharedElement Spec;
        public readonly MatrixTransform Transform = new();
        public RectangleGeometry? Clip;
        /// X is the left edge relative to the island centre line.
        public Spring X, Y, W, H, Radius, Opacity;
        /// Separate 120 ms fade used when the new state has no place for the element.
        public Tween Fade = new(1);
        public bool Leaving;
        public double BodyWidth;
        public Size Natural;
    }

    readonly List<Item> _items = new();

    /// wanted: the attached activity's elements (empty when no state shows them).
    public void Update(IReadOnlyList<SharedElement> wanted, IslandState state, IslandLook look, Size body, double currentBodyWidth, SpringConfig config, bool snap)
    {
        foreach (var item in _items)
            if (!wanted.Any(w => ReferenceEquals(w.Element, item.Spec.Element))) Leave(item, body, config, snap);

        foreach (var spec in wanted)
        {
            ElementPose? found = null;
            Log.Try($"pose {spec.Key}", () => found = spec.PoseFor(state, look, body));
            var item = _items.Find(i => ReferenceEquals(i.Spec.Element, spec.Element));
            if (found is not { } pose)
            {
                if (item != null) Leave(item, body, config, snap);
                continue;
            }

            double x = pose.X - body.Width / 2;
            bool added = item == null;
            if (item == null) item = Add(spec, pose, x, body, currentBodyWidth);
            else
            {
                item.Spec = spec;
                if (item.Leaving) { item.Leaving = false; item.Fade.Start(1, 0.12); }
            }

            item.BodyWidth = body.Width;
            Retarget(ref item.X, x, config);
            Retarget(ref item.Y, pose.Y, config);
            Retarget(ref item.W, pose.Width, config);
            Retarget(ref item.H, pose.Height, config);
            Retarget(ref item.Radius, pose.Radius, config);
            Retarget(ref item.Opacity, pose.Opacity, config);
            if (snap)
            {
                item.X.Snap(x); item.Y.Snap(pose.Y); item.W.Snap(pose.Width); item.H.Snap(pose.Height);
                item.Radius.Snap(pose.Radius); item.Opacity.Snap(pose.Opacity);
                if (added) { item.Fade.Snap(0); item.Fade.Start(1, 0.12); }
            }
            Place(item);
        }
    }

    Item Add(SharedElement spec, ElementPose pose, double x, Size body, double currentBodyWidth)
    {
        var element = spec.Element;
        IslandSurface.Detach(element);
        var natural = new Size(Math.Max(1, spec.NaturalSize.Width), Math.Max(1, spec.NaturalSize.Height));
        element.Width = natural.Width; element.Height = natural.Height;
        SetLeft(element, 0); SetTop(element, 0);
        var item = new Item { Spec = spec, Natural = natural };
        element.RenderTransform = item.Transform;
        element.RenderTransformOrigin = default;
        if (spec.ClipToRadius) element.Clip = item.Clip = new RectangleGeometry(new Rect(natural));

        // No previous pose: appear small and clear. The centre starts where it would sit in the island's
        // current width, so it grows out with the edge instead of waiting outside the shape.
        double centre = (x + pose.Width / 2) * Math.Min(1, currentBodyWidth / Math.Max(1, body.Width));
        const double start = 0.4;
        item.W = new Spring(pose.Width * start, Springs.Open);
        item.H = new Spring(pose.Height * start, Springs.Open);
        item.X = new Spring(centre - pose.Width * start / 2, Springs.Open);
        item.Y = new Spring(pose.Y + pose.Height * (1 - start) / 2, Springs.Open);
        item.Radius = new Spring(pose.Radius * start, Springs.Open);
        item.Opacity = new Spring(0, Springs.Open);
        item.BodyWidth = body.Width;
        _items.Add(item);
        Children.Add(element);
        return item;
    }

    static void Leave(Item item, Size body, SpringConfig config, bool snap)
    {
        if (snap)
        {
            // reduced motion: stay put and fade
            if (!item.Leaving) { item.Leaving = true; item.Fade.Start(0, 0.12); }
            return;
        }
        // shrink a little (once) and keep the same relative place in the shape while fading
        double shrink = item.Leaving ? 1 : 0.6;
        if (!item.Leaving) { item.Leaving = true; item.Fade.Start(0, 0.12); }
        double ratio = body.Width / Math.Max(1, item.BodyWidth);
        if (ratio == 1 && shrink == 1) return;
        double width = item.W.Target, height = item.H.Target;
        double centre = (item.X.Target + width / 2) * ratio;
        Retarget(ref item.X, centre - width * shrink / 2, config);
        Retarget(ref item.Y, item.Y.Target + height * (1 - shrink) / 2, config);
        Retarget(ref item.W, width * shrink, config);
        Retarget(ref item.H, height * shrink, config);
        Retarget(ref item.Radius, item.Radius.Target * shrink, config);
        item.BodyWidth = body.Width;
    }

    static void Retarget(ref Spring spring, double target, SpringConfig config)
    {
        if (spring.Target == target) return;
        spring.Config = config;
        spring.Target = target;
    }

    public bool Step(double dt)
    {
        bool moving = false;
        for (int i = _items.Count - 1; i >= 0; i--)
        {
            var item = _items[i];
            moving |= item.X.Step(dt);
            moving |= item.Y.Step(dt);
            moving |= item.W.Step(dt);
            moving |= item.H.Step(dt);
            moving |= item.Radius.Step(dt);
            moving |= item.Opacity.Step(dt, 0.001);
            moving |= item.Fade.Step(dt);
            if (item.Leaving && !item.Fade.IsMoving)
            {
                Children.Remove(item.Spec.Element);
                _items.RemoveAt(i);
                continue;
            }
            Place(item);
        }
        return moving;
    }

    static void Place(Item item)
    {
        double w = Math.Max(0.1, item.W.Value), h = Math.Max(0.1, item.H.Value);
        double sx = w / item.Natural.Width, sy = h / item.Natural.Height;
        item.Transform.Matrix = new Matrix(sx, 0, 0, sy, item.X.Value, item.Y.Value);
        item.Spec.Element.Opacity = Math.Clamp(item.Opacity.Value * item.Fade.Value, 0, 1);
        if (item.Clip != null)
        {
            double r = Math.Clamp(item.Radius.Value, 0, Math.Min(w, h) / 2);
            item.Clip.RadiusX = r / sx;
            item.Clip.RadiusY = r / sy;
        }
    }
}
