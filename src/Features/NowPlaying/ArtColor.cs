using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ShourZnotch.Features.NowPlaying;

/// The colour the bars take from a picture: the strongest hue, lifted so that it reads on black.
static class ArtColor
{
    /// Null when the picture is too grey or dark to have a colour. Works on any thread for frozen bitmaps.
    public static Color? From(BitmapSource art)
    {
        var small = new TransformedBitmap(art, new ScaleTransform(24.0 / art.PixelWidth, 24.0 / art.PixelHeight));
        var bgra = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);
        int width = bgra.PixelWidth, height = bgra.PixelHeight, stride = width * 4;
        var pixels = new byte[stride * height];
        bgra.CopyPixels(pixels, stride, 0);

        var weight = new double[12];
        var red = new double[12];
        var green = new double[12];
        var blue = new double[12];
        int kept = 0;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            double b = pixels[i] / 255.0, g = pixels[i + 1] / 255.0, r = pixels[i + 2] / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            double value = max, saturation = max <= 0 ? 0 : (max - min) / max;
            if (saturation < 0.25 || value < 0.2) continue;
            kept++;
            int bucket = (int)(Hue(r, g, b, max, min) / 30) % 12;
            double w = saturation * value;
            weight[bucket] += w;
            red[bucket] += r * w;
            green[bucket] += g * w;
            blue[bucket] += b * w;
        }
        if (kept < width * height * 0.08) return null;

        int best = 0;
        for (int i = 1; i < 12; i++) if (weight[i] > weight[best]) best = i;
        double br = red[best] / weight[best], bg = green[best] / weight[best], bb = blue[best] / weight[best];
        double top = Math.Max(br, Math.Max(bg, bb)), bottom = Math.Min(br, Math.Min(bg, bb));
        double sat = Math.Min(0.85, top <= 0 ? 0 : (top - bottom) / top);
        return FromHsv(Hue(br, bg, bb, top, bottom), sat, Math.Max(0.75, top));
    }

    static double Hue(double r, double g, double b, double max, double min)
    {
        double delta = max - min;
        if (delta <= 0) return 0;
        double hue = max == r ? (g - b) / delta % 6 : max == g ? (b - r) / delta + 2 : (r - g) / delta + 4;
        hue *= 60;
        return hue < 0 ? hue + 360 : hue;
    }

    static Color FromHsv(double h, double s, double v)
    {
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        var (r, g, b) = ((int)(h / 60) % 6) switch
        {
            0 => (c, x, 0.0),
            1 => (x, c, 0.0),
            2 => (0.0, c, x),
            3 => (0.0, x, c),
            4 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }
}
