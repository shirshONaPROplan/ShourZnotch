using System.Windows;
using System.Windows.Media;

namespace ShourZnotch.Core;

/// All sizes in DIPs at Scale = 1.
public static class Metrics
{
    public const double WindowWidth = 640, WindowHeight = 440;
    public const double PillTop = 8;
    public const double CompactWidth = 230, CompactHeight = 36.67;
    public const double DetachedGap = 8, DetachedSize = 36.67, DetachedSizeNotch = 30, DetachedTopNotch = 3;
    public const double PanelWidth = 560, PanelPadding = 16, PanelHeader = 60;

    /// Body size of a state. "wanted" is the activity's, alert's or page's own size where the state has one.
    public static Size BodySize(IslandState state, IslandLook look, Size wanted) => state switch
    {
        IslandState.Hidden => look == IslandLook.Pill ? new(90, 4) : new(150, 1),
        IslandState.Line => look == IslandLook.Pill ? new(120, 5) : new(150, 4),
        IslandState.Idle => look == IslandLook.Pill ? new(126, 36.67) : new(190, 32),
        IslandState.Compact => look == IslandLook.Pill ? wanted : new(wanted.Width + 50, 32),
        IslandState.AlertWide => look == IslandLook.Pill ? wanted : new(wanted.Width + 20, 34),
        _ => wanted,
    };

    /// Corner radius r (bottom corners in Notch look) and shoulder radius s (Notch only).
    public static (double Corner, double Shoulder) Radii(IslandState state, IslandLook look, Size body)
    {
        if (look == IslandLook.Pill)
            return state switch
            {
                IslandState.Expanded or IslandState.AlertExpanded => (Math.Min(44, body.Height / 2), 0),
                IslandState.Panel => (40, 0),
                _ => (body.Height / 2, 0),
            };
        return state switch
        {
            IslandState.Hidden => (0.5, 0),
            IslandState.Line => (3, 2),
            IslandState.Idle or IslandState.Compact or IslandState.AlertWide => (11, 6),
            _ => (32, 14),
        };
    }

    public static double Top(IslandState state, IslandLook look) => look == IslandLook.Notch ? 0
        : state switch { IslandState.Hidden => -8, IslandState.Line => 0, _ => PillTop };
}

/// Draws the island outline. Coordinates: x centred on 0, y = 0 at the top of the body.
public static class ShapeBuilder
{
    public const double Smoothing = 0.6;

    /// Reuse one unfrozen StreamGeometry per visual; call every frame while the shape moves.
    public static void Build(StreamGeometry target, double w, double h, double r, double s, IslandLook look)
    {
        w = Math.Max(1, w); h = Math.Max(1, h);
        r = Math.Clamp(r, 0, Math.Min(w, h) / 2);
        using var c = target.Open();
        double L = -w / 2, R = w / 2;
        if (look == IslandLook.Pill)
        {
            var k = Corner.For(r, Math.Min(w, h) / 2);
            c.BeginFigure(new Point(L + k.P, 0), true, true);
            c.LineTo(new Point(R - k.P, 0), true, false);
            k.Draw(c, R, 0, 1, 0, 0, 1);      // top-right: along +x then +y
            c.LineTo(new Point(R, h - k.P), true, false);
            k.Draw(c, R, h, 0, 1, -1, 0);     // bottom-right
            c.LineTo(new Point(L + k.P, h), true, false);
            k.Draw(c, L, h, -1, 0, 0, -1);    // bottom-left
            c.LineTo(new Point(L, k.P), true, false);
            k.Draw(c, L, 0, 0, -1, 1, 0);     // top-left
        }
        else
        {
            s = Math.Clamp(s, 0, h / 2);
            r = Math.Min(r, h - s);
            var k = Corner.For(r, Math.Min(w / 2, h - s));
            // starts 1 DIP above the screen edge so no antialiased seam shows
            c.BeginFigure(new Point(L - s, -1), true, true);
            c.LineTo(new Point(R + s, -1), true, false);
            c.LineTo(new Point(R + s, 0), true, false);
            c.BezierTo(new Point(R + s * 0.36, 0), new Point(R, s * 0.36), new Point(R, s), true, true);
            c.LineTo(new Point(R, h - k.P), true, false);
            k.Draw(c, R, h, 0, 1, -1, 0);
            c.LineTo(new Point(L + k.P, h), true, false);
            k.Draw(c, L, h, -1, 0, 0, -1);
            c.LineTo(new Point(L, s), true, false);
            c.BezierTo(new Point(L, s * 0.36), new Point(L - s * 0.36, 0), new Point(L - s, 0), true, true);
        }
    }

    /// Continuous corner = bezier (curvature 0 -> 1/r), circular arc, bezier (1/r -> 0).
    readonly struct Corner
    {
        public readonly double P, A, B, C, D, Rad, Arc;
        Corner(double p, double a, double b, double c, double d, double rad, double arc) { P = p; A = a; B = b; C = c; D = d; Rad = rad; Arc = arc; }

        public static Corner For(double r, double budget)
        {
            if (r < 0.01) return default;
            double xi = Math.Clamp(Math.Min(Smoothing, budget / r - 1), 0, 1);
            double p = Math.Min((1 + xi) * r, budget);
            double theta = 90 * (1 - xi) * Math.PI / 180;
            double arc = Math.Sin(theta / 2) * r * Math.Sqrt(2);
            double alpha = (Math.PI / 2 - theta) / 2;
            double p34 = r * Math.Tan(alpha / 2);
            double beta = xi * Math.PI / 4;
            double c = p34 * Math.Cos(beta), d = c * Math.Tan(beta);
            double b = Math.Max(0, (p - arc - c - d) / 3), a = 2 * b;
            return new Corner(p, a, b, c, d, r, arc);
        }

        /// (vx,vy) = corner vertex, (ux,uy) = travel direction in, (nx,ny) = travel direction out.
        public void Draw(StreamGeometryContext g, double vx, double vy, double ux, double uy, double nx, double ny)
        {
            if (P < 0.01) { g.LineTo(new Point(vx, vy), true, false); return; }
            double sx = vx - ux * P, sy = vy - uy * P;
            Point At(double along, double across) => new(sx + ux * along + nx * across, sy + uy * along + ny * across);
            g.BezierTo(At(A, 0), At(A + B, 0), At(A + B + C, D), true, true);
            g.ArcTo(At(A + B + C + Arc, D + Arc), new Size(Rad, Rad), 0, false, SweepDirection.Clockwise, true, true);
            double e = P;
            g.BezierTo(At(e, e - A - B), At(e, e - A), At(e, e), true, true);
        }
    }
}