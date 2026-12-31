using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace ShourZnotch.Core;

/// A small burst of coloured dots from under the island, for good news such as a finished render. They fly out,
/// fall and fade within a second, take no clicks, and remove themselves.
static class Burst
{
    public const int Pieces = 22;
    public const double Life = 1.0;
    static readonly Color[] Colours =
    [
        Color.FromRgb(0x30, 0xD1, 0x58), Color.FromRgb(0x0A, 0x84, 0xFF), Color.FromRgb(0xFF, 0xD6, 0x0A),
        Color.FromRgb(0xFF, 0x37, 0x5F), Color.FromRgb(0x64, 0xD2, 0xFF),
    ];

    public static void From(Canvas host, Rect body)
    {
        var dots = new List<(Ellipse Dot, Point At, Vector Speed)>();
        for (int i = 0; i < Pieces; i++)
        {
            double across = (i + 0.5) / Pieces, lean = across * 2 - 1;      // -1 at the left end, +1 at the right
            double size = 4 + i % 3;
            var dot = new Ellipse { Width = size, Height = size, Fill = Theme.Freeze(Colours[i % Colours.Length]), IsHitTestVisible = false };
            var at = new Point(body.Left + across * body.Width - size / 2, body.Bottom - 6);
            // spread by the place along the edge, uneven enough not to look like a comb
            var speed = new Vector(lean * 150 + (i % 5 - 2) * 14, 40 + (i * 37 % 90));
            Canvas.SetLeft(dot, at.X);
            Canvas.SetTop(dot, at.Y);
            host.Children.Add(dot);
            dots.Add((dot, at, speed));
        }
        double time = 0;
        FrameClock.Run(dt =>
        {
            time += dt;
            foreach (var (dot, at, speed) in dots)
            {
                Canvas.SetLeft(dot, at.X + speed.X * time);
                Canvas.SetTop(dot, at.Y + speed.Y * time + 90 * time * time);
                dot.Opacity = Math.Clamp((Life - time) / 0.4, 0, 1);
            }
            if (time < Life) return true;
            foreach (var (dot, _, _) in dots) host.Children.Remove(dot);
            return false;
        });
    }
}
