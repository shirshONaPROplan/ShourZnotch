using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ShourZnotch.Core;

namespace ShourZnotch.Features.NowPlaying;

/// Made-up covers for sample scenes, drawn in code. No real artwork.
static class DemoArt
{
    /// 0: warm sunset. 1: blue night.
    public static BitmapSource Make(int style, int pixels = 120)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(pixels / 120.0, pixels / 120.0));
            var (top, bottom, disc, hill) = style == 0
                ? (Color.FromRgb(0xFF, 0xB2, 0x3E), Color.FromRgb(0x8E, 0x1B, 0x2F), Color.FromRgb(0xFF, 0xE2, 0x9A), Color.FromRgb(0x23, 0x0F, 0x1C))
                : (Color.FromRgb(0x35, 0x6D, 0xF3), Color.FromRgb(0x14, 0x0B, 0x4A), Color.FromRgb(0xD6, 0xE8, 0xFF), Color.FromRgb(0x08, 0x10, 0x2B));
            dc.DrawRectangle(new LinearGradientBrush(top, bottom, 55), null, new Rect(0, 0, 120, 120));
            dc.DrawEllipse(Theme.Freeze(disc), null, new Point(72, 50), 27, 27);
            dc.DrawGeometry(Theme.Freeze(hill), null, Geometry.Parse("M0,86 C36,54 66,114 120,74 L120,120 L0,120 Z"));
            dc.Pop();
        }
        var bitmap = new RenderTargetBitmap(pixels, pixels, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }
}
