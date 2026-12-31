using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ShourZnotch.Core;

namespace ShourZnotch.Features.Calendar;

/// Text drawn by hand, so that the date and the month can be placed to the DIP.
static class CalendarInk
{
    public static readonly Brush Red = Theme.Freeze(Theme.Red);

    public static Typeface Face(FontFamily family, FontWeight weight) => new(family, FontStyles.Normal, weight, FontStretches.Normal);

    public static FormattedText Text(Visual on, string text, CultureInfo culture, Typeface face, double size, Brush brush)
        => new(text, culture, FlowDirection.LeftToRight, face, size, brush, VisualTreeHelper.GetDpi(on).PixelsPerDip);
}

/// The circle's face: a short weekday over the day of the month. One size fits the pill and the notch circle.
sealed class DateIcon : FrameworkElement
{
    static readonly Typeface Weekday = CalendarInk.Face(Theme.Small, FontWeights.SemiBold);
    static readonly Typeface Day = CalendarInk.Face(Theme.Display, FontWeights.Normal);

    DateTime _today;
    CultureInfo _culture = CultureInfo.InvariantCulture;

    public DateIcon()
    {
        Width = Height = 28;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
    }

    public void Set(DateTime today, CultureInfo culture)
    {
        _today = today;
        _culture = culture;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var name = _culture.DateTimeFormat.GetAbbreviatedDayName(_today.DayOfWeek);
        var week = CalendarInk.Text(this, name, _culture, Weekday, 7.5, CalendarInk.Red);
        if (week.Width > 19) week.SetFontSize(7.5 * 19 / week.Width);     // long names in some languages
        Draw(dc, week, 9.5);
        Draw(dc, CalendarInk.Text(this, _today.Day.ToString(_culture), _culture, Day, 16, Theme.Primary), 23);
    }

    static void Draw(DrawingContext dc, FormattedText text, double baseline)
        => dc.DrawText(text, new Point(14 - text.Width / 2, baseline - text.Baseline));
}

/// The opened card: today on the left (also while browsing), a month on the right.
sealed class CalendarView : Grid
{
    readonly TextBlock _weekday = Theme.Text("", 15, FontWeights.SemiBold, CalendarInk.Red);
    readonly TextBlock _day = Theme.Text("", 64, FontWeights.Normal);
    internal readonly MonthGrid Month = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(151, 12, 0, 0) };

    public CalendarView()
    {
        var today = new StackPanel { Width = 112, Margin = new Thickness(26, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        _day.Margin = new Thickness(-3, -12, 0, 0);
        today.Children.Add(_weekday);
        today.Children.Add(_day);
        Children.Add(today.In(0));
        Children.Add(Month.In(1));
    }

    public void Set(DateTime today, CultureInfo culture, int offset)
    {
        _weekday.Text = culture.DateTimeFormat.GetDayName(today.DayOfWeek);
        _day.Text = today.Day.ToString(culture);
        Month.Set(today, culture, offset);
        System.Windows.Automation.AutomationProperties.SetName(this, today.ToString("D", culture));
    }
}

/// One month, drawn in one pass: title, weekday heads, days, and a red disc behind today.
sealed class MonthGrid : FrameworkElement
{
    const double Column = 28, DaysTop = 40, DaysHeight = 132;

    static readonly Typeface TitleFace = CalendarInk.Face(Theme.Body, FontWeights.SemiBold);
    static readonly Typeface HeadFace = CalendarInk.Face(Theme.Small, FontWeights.SemiBold);
    static readonly Typeface DayFace = CalendarInk.Face(Theme.Body, FontWeights.Medium);
    static readonly Typeface TodayFace = CalendarInk.Face(Theme.Body, FontWeights.SemiBold);

    CultureInfo _culture = CultureInfo.InvariantCulture;

    public MonthGrid()
    {
        Width = 7 * Column;
        Height = DaysTop + DaysHeight;
    }

    internal MonthLayout Layout { get; private set; }
    internal string Title { get; private set; } = "";
    /// The day to circle, or null if today is not in the month shown.
    internal int? TodayCell { get; private set; }

    public void Set(DateTime today, CultureInfo culture, int offset)
    {
        var shown = new DateTime(today.Year, today.Month, 1).AddMonths(offset);
        _culture = culture;
        Layout = MonthLayout.Of(shown.Year, shown.Month, culture.DateTimeFormat.FirstDayOfWeek);
        // built by hand so that a culture with another calendar does not mix the two
        Title = culture.DateTimeFormat.GetMonthName(shown.Month) + " " + shown.Year.ToString(culture);
        TodayCell = shown.Year == today.Year && shown.Month == today.Month ? today.Day : null;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (Layout.Days == 0) return;
        var title = CalendarInk.Text(this, Title, _culture, TitleFace, 13, Theme.Primary);
        dc.DrawText(title, new Point(8, 9 - title.Height / 2));

        var first = _culture.DateTimeFormat.FirstDayOfWeek;
        for (int column = 0; column < 7; column++)
        {
            var name = _culture.DateTimeFormat.ShortestDayNames[(int)MonthLayout.Weekday(column, first)];
            Centre(dc, CalendarInk.Text(this, name, _culture, HeadFace, 11, Theme.Secondary), column, 31);
        }

        double row = DaysHeight / Layout.Rows;
        for (int day = 1; day <= Layout.Days; day++)
        {
            var (r, column) = Layout.Cell(day);
            double y = DaysTop + row * (r + 0.5);
            bool today = day == TodayCell;
            if (today) dc.DrawEllipse(CalendarInk.Red, null, new Point(Column * (column + 0.5), y), 10.5, 10.5);
            var weekday = MonthLayout.Weekday(column, first);
            var brush = today ? Theme.Primary : weekday is DayOfWeek.Saturday or DayOfWeek.Sunday ? Theme.Secondary : Theme.Primary;
            // digits have no descenders, so the line box centres them 1 DIP low
            Centre(dc, CalendarInk.Text(this, day.ToString(_culture), _culture, today ? TodayFace : DayFace, 12, brush), column, y - 1);
        }
    }

    static void Centre(DrawingContext dc, FormattedText text, int column, double y)
        => dc.DrawText(text, new Point(Column * (column + 0.5) - text.Width / 2, y - text.Height / 2));
}
