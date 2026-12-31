using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace ShourZnotch.Core;

/// The time on the resting island, as on an iPhone. Its timer runs only while the text is on screen.
static class ClockText
{
    public static string Format(DateTime time, CultureInfo culture)
        // iPhone writes 4:52, not 04:52, on a 12-hour clock
        => time.ToString(culture.DateTimeFormat.ShortTimePattern.Replace("t", "").Replace("hh", "h").Trim(), culture);

    public static TextBlock Create()
    {
        var text = Theme.Number("", 17, FontWeights.SemiBold);
        text.FontFamily = Theme.Display;
        text.HorizontalAlignment = HorizontalAlignment.Center;
        text.IsHitTestVisible = false;
        text.Margin = new Thickness(0, 0, 0, 2);   // digits have no descenders, so the line box centres them 1 DIP low
        var timer = new DispatcherTimer(DispatcherPriority.Normal);
        void Show()
        {
            CultureInfo.CurrentCulture.ClearCachedData();   // follows a 12/24 h or time zone change
            TimeZoneInfo.ClearCachedData();
            var now = DateTime.Now;
            text.Text = Format(now, new CultureInfo(CultureInfo.CurrentCulture.Name));
            timer.Interval = TimeSpan.FromMilliseconds(60_000 - now.Second * 1000 - now.Millisecond);
        }
        timer.Tick += (_, _) => Show();
        text.Loaded += (_, _) => { Show(); timer.Start(); };
        text.Unloaded += (_, _) => timer.Stop();
        Show();     // snapshots never raise Loaded
        return text;
    }
}
