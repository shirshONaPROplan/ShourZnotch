using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ShourZnotch.Core;

namespace ShourZnotch.Features.Audio;

static class AudioGlyphs
{
    public const string Speaker = "\uE7F5", Headphones = "\uE7F6", Muted = "\uE74F", Sound = "\uE767";

    /// Windows does not say what kind of device this is, so the name has to do.
    public static string ForDevice(string name)
    {
        foreach (var word in new[] { "head", "ear", "buds", "airpods" })
            if (name.Contains(word, StringComparison.OrdinalIgnoreCase)) return Headphones;
        return Speaker;
    }

    /// Speaker with no, one, two or three waves.
    public static string ForLevel(double volume, bool muted) =>
        muted ? Muted : volume <= 0.001 ? "\uE992" : volume < 0.34 ? "\uE993" : volume < 0.67 ? "\uE994" : "\uE995";

}
