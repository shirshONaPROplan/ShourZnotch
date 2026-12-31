using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace ShourZnotch.Features.Studio;

/// Two eyes on the black bubble, blinking and glancing about: white while Claude is not at work, green when a task is
/// finished, red when it needs you or was stopped. The pictures are made once and only swapped.
static class Mascot
{
    internal enum Face { Open, Shut, Left, Right }

    public static readonly Color Rest = Colors.White, Done = Color.FromRgb(0x32, 0xD7, 0x4B), Needs = Color.FromRgb(0xFF, 0x45, 0x3A);

    static readonly Dictionary<(Face, Color), ImageSource> Made = new();

    internal static ImageSource Draw(Face face, Color colour)
    {
        if (Made.TryGetValue((face, colour), out var made)) return made;
        var ink = new SolidColorBrush(colour);
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 100, 100));
            double aside = face == Face.Left ? -9 : face == Face.Right ? 9 : 0;
            foreach (var x in new[] { 32.0, 68.0 })
                if (face == Face.Shut) dc.DrawRoundedRectangle(ink, null, new Rect(x - 12, 45, 24, 10), 5, 5);
                else dc.DrawEllipse(ink, null, new Point(x + aside, 50), 8.5, 21);
        }
        var picture = new DrawingImage(group);
        picture.Freeze();
        return Made[(face, colour)] = picture;
    }

    // what is shown, and for how many seconds, round and round
    static readonly (Face, double)[] Steps =
        { (Face.Open, 3), (Face.Shut, 0.14), (Face.Open, 2), (Face.Left, 1.1), (Face.Open, 0.5), (Face.Right, 1.1), (Face.Open, 2.5), (Face.Shut, 0.14), (Face.Open, 0.18), (Face.Shut, 0.14) };

    public static FrameworkElement Picture(Color colour, double size)
    {
        var picture = new Image { Source = Draw(Face.Open, colour), Width = size * 1.5, Height = size * 1.5, Margin = new Thickness(-size * 0.25) };
        if (ShourZnotch.Features.NowPlaying.Calm.On) return picture;
        int at = 0;
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(Steps[0].Item2) };
        timer.Tick += (_, _) =>
        {
            var (face, seconds) = Steps[at = (at + 1) % Steps.Length];
            picture.Source = Draw(face, colour);
            timer.Interval = TimeSpan.FromSeconds(seconds);
        };
        // holds still on a locked screen, in light mode and when it is not on screen
        ShourZnotch.Core.Decor.Animate(picture, timer);
        return picture;
    }
}
