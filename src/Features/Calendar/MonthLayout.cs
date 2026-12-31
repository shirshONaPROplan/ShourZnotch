namespace ShourZnotch.Features.Calendar;

/// Where the days of a month go in a grid of seven columns. Lead = empty cells before the 1st. Rows = 4, 5 or 6.
readonly record struct MonthLayout(int Year, int Month, int Lead, int Days, int Rows)
{
    public static MonthLayout Of(int year, int month, DayOfWeek first)
    {
        int lead = ((int)new DateTime(year, month, 1).DayOfWeek - (int)first + 7) % 7;
        int days = DateTime.DaysInMonth(year, month);
        return new MonthLayout(year, month, lead, days, (lead + days + 6) / 7);
    }

    public (int Row, int Column) Cell(int day) => ((Lead + day - 1) / 7, (Lead + day - 1) % 7);

    public static DayOfWeek Weekday(int column, DayOfWeek first) => (DayOfWeek)(((int)first + column) % 7);

    /// Local time until just after the next midnight; through UTC so 23 and 25 hour days are right.
    public static TimeSpan UntilTomorrow(DateTime now)
    {
        var wait = now.Date.AddDays(1).ToUniversalTime() - now.ToUniversalTime() + TimeSpan.FromMilliseconds(50);
        return wait > TimeSpan.FromMilliseconds(50) ? wait : TimeSpan.FromMilliseconds(50);
    }
}
