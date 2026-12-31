using System.Globalization;

namespace ShourZnotch.Core;

static partial class LogicMain
{
    static void ClockTests()
    {
        string At(string pattern, int hour)
        {
            var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            culture.DateTimeFormat.ShortTimePattern = pattern;
            return ClockText.Format(new DateTime(2026, 1, 1, hour, 5, 0), culture);
        }
        Check("12 h, no AM/PM", At("h:mm tt", 16), "4:05");
        Check("24 h", At("HH:mm", 16), "16:05");
        Check("AM/PM in front", At("tt h:mm", 16), "4:05");
        Check("12 h, no leading zero", At("hh:mm tt", 16), "4:05");
        Check("midnight in 12 h", At("h:mm tt", 0), "12:05");
    }
}
