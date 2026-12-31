using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ShourZnotch.Core;

namespace ShourZnotch.Features.Studio;

/// Small building blocks shared by the views of this package (also used by Features\System).
static class StudioUi
{
    public static readonly Brush Orange = Theme.Freeze(Theme.Orange);
    public static readonly Brush Red = Theme.Freeze(Theme.Red);
    public static readonly Brush Green = Theme.Freeze(Theme.Green);
    public static readonly Brush Blue = Theme.Freeze(Theme.Blue);
    public static readonly Brush Teal = Theme.Freeze(Theme.Teal);
    public static readonly Brush Terracotta = Theme.Freeze(Theme.Terracotta);

    static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-GB");

    public static string Gb(double bytes) => (bytes / 1073741824.0).ToString("0.0", CultureInfo.InvariantCulture);

    public static string Percent(double value) => Math.Round(value).ToString("0", CultureInfo.InvariantCulture) + "%";

    public static string Rate(double bytesPerSecond)
    {
        var c = CultureInfo.InvariantCulture;
        if (bytesPerSecond >= 1048576) return (bytesPerSecond / 1048576).ToString("0.0", c) + " MB/s";
        return (bytesPerSecond / 1024).ToString("0", c) + " KB/s";
    }

    /// "Friday 8 January, 9:00 am"
    public static string DateWords(DateTime when) =>
        when.ToString("dddd d MMMM", English) + ", " + when.ToString("h:mm", English) + (when.Hour < 12 ? " am" : " pm");

    /// "under 1 min", "12 min", "2 h 5 min"
    public static string Duration(TimeSpan t)
    {
        if (t.TotalMinutes < 1) return "under 1 min";
        if (t.TotalHours < 1) return $"{(int)t.TotalMinutes} min";
        return t.Minutes == 0 ? $"{(int)t.TotalHours} h" : $"{(int)t.TotalHours} h {t.Minutes} min";
    }

    public static TextBlock Secondary(string text, double size = 11.5) =>
        Theme.Text(text, size, size < 12 ? FontWeights.Medium : FontWeights.Normal, Theme.Secondary);

    /// A rounded progress bar. Change it with SetBar.
    public static Grid Bar(double width, double height, double fraction, Brush brush)
    {
        var grid = new Grid { Width = width, Height = height };
        grid.Children.Add(new Border { Background = Theme.Fill, CornerRadius = new CornerRadius(height / 2) });
        grid.Children.Add(new Border
        {
            Background = brush, CornerRadius = new CornerRadius(height / 2),
            HorizontalAlignment = HorizontalAlignment.Left,
        });
        SetBar(grid, fraction, brush);
        return grid;
    }

    public static void SetBar(Grid bar, double fraction, Brush brush)
    {
        var fill = (Border)bar.Children[1];
        fraction = double.IsFinite(fraction) ? Math.Clamp(fraction, 0, 1) : 0;
        fill.Background = brush;
        fill.Width = fraction <= 0 ? 0 : Math.Max(bar.Height, bar.Width * fraction);
    }

    /// Icon on the left, two lines of text, optional element on the right: the body of most expanded alerts.
    public static FrameworkElement IconRow(string glyph, Brush iconBrush, string title, string subtitle, FrameworkElement? right = null, double padding = 24)
    {
        var root = new Grid { Margin = new Thickness(padding, 0, padding, 0) };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = Theme.Icon(glyph, 28, iconBrush);
        icon.Margin = new Thickness(0, 0, 16, 0);
        root.Children.Add(icon.In(0));

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Theme.Text(title, 16, FontWeights.SemiBold));
        var second = Secondary(subtitle, 13);
        second.Margin = new Thickness(0, 2, 0, 0);
        text.Children.Add(second);
        Grid.SetColumn(text, 1);
        root.Children.Add(text.In(0));

        if (right != null)
        {
            right.Margin = new Thickness(12, 0, 0, 0);
            right.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(right, 2);
            root.Children.Add(right.In(1));
        }
        return root;
    }

    /// Opens a program, a folder or a file the way a double-click would.
    public static void Launch(string file, string arguments, Action<string> log)
    {
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file, arguments) { UseShellExecute = true });
        }
        catch (Exception ex) { log($"Could not open {System.IO.Path.GetFileName(file)}: {ex.Message}"); }
    }
}
