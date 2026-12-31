using System.Globalization;

namespace ShourZnotch.Features.Studio;

public sealed class JurySettings
{
    public const string Section = "jury";
    public string Title { get; set; } = "Jury";
    /// Null = not set, and then nothing is shown.
    public DateTime? Date { get; set; }
    public string Time { get; set; } = "09:00";
    public int ShowDays { get; set; } = 30;
    /// Which date the list below belongs to, and which reminders were already given for it.
    public string? FiredFor { get; set; }
    public List<string> Fired { get; set; } = new();
}

/// The countdown rules of DESIGN B5, without clock or UI.
static class JuryClock
{
    public static readonly (string Key, TimeSpan Before)[] Reminders =
    {
        ("7d", TimeSpan.FromDays(7)), ("3d", TimeSpan.FromDays(3)), ("24h", TimeSpan.FromHours(24)), ("3h", TimeSpan.FromHours(3)),
    };
    public const string Zero = "zero";

    public static DateTime? Target(JurySettings s) =>
        s.Date is { } date && TryTime(s.Time, out var time) ? date.Date + time : null;

    /// "9:00", "14.30", "9am", "2:30 pm".
    public static bool TryTime(string? text, out TimeSpan time)
    {
        time = default;
        var t = (text ?? "").Trim().ToLowerInvariant().Replace(" ", "").Replace("a.m.", "am").Replace("p.m.", "pm");
        bool am = t.EndsWith("am"), pm = t.EndsWith("pm");
        if (am || pm) t = t[..^2];
        var parts = t.Split(':', '.');
        if (parts.Length > 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int hour)) return false;
        int minute = 0;
        if (parts.Length == 2 && (parts[1].Length != 2 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out minute))) return false;
        if (am || pm)
        {
            if (hour is < 1 or > 12) return false;
            hour = hour % 12 + (pm ? 12 : 0);
        }
        if (hour is < 0 or > 23 || minute is < 0 or > 59) return false;
        time = new TimeSpan(hour, minute, 0);
        return true;
    }

    public static bool Visible(TimeSpan left, int showDays) => left > TimeSpan.Zero && left <= TimeSpan.FromDays(showDays);

    /// Share of the last N days that is still left, for the ring.
    public static double Share(TimeSpan left, int showDays) => Math.Clamp(left.TotalDays / Math.Max(1, showDays), 0, 1);

    /// "12d" from 48 hours on, then "31h", and under an hour "20m".
    public static string Compact(TimeSpan left)
    {
        if (left.TotalHours >= 48) return $"{(int)left.TotalDays}d";
        if (left.TotalHours >= 1) return $"{(int)left.TotalHours}h";
        return $"{Math.Max(1, (int)Math.Ceiling(left.TotalMinutes))}m";
    }

    /// Whole days, hours and minutes left; a started minute counts.
    public static (int Days, int Hours, int Minutes) Parts(TimeSpan left)
    {
        var minutes = (long)Math.Max(0, Math.Ceiling(left.TotalMinutes - 0.001));
        return ((int)(minutes / 1440), (int)(minutes / 60 % 24), (int)(minutes % 60));
    }

    /// Call on every tick. Returns the reminder to show now ("7d" ... "3h" or "zero"), or null.
    /// changed is true when the settings need saving.
    public static string? Due(JurySettings s, DateTime now, out bool changed)
    {
        changed = false;
        if (Target(s) is not { } target) return null;
        var left = target - now;

        var id = target.ToString("s", CultureInfo.InvariantCulture);
        if (s.FiredFor != id)
        {
            // a date has just been set: what is already behind us is not announced
            s.FiredFor = id;
            s.Fired = Reminders.Where(r => left <= r.Before).Select(r => r.Key).ToList();
            if (left <= TimeSpan.Zero) s.Fired.Add(Zero);
            changed = true;
            return null;
        }

        if (left <= TimeSpan.Zero)
        {
            if (s.Fired.Contains(Zero)) return null;
            s.Fired.Add(Zero);
            changed = true;
            return left > TimeSpan.FromHours(-3) ? Zero : null;   // long over: stay quiet
        }

        string? due = null;
        foreach (var (key, before) in Reminders)
        {
            if (left > before || s.Fired.Contains(key)) continue;
            s.Fired.Add(key);
            changed = true;
            due = key;          // the list runs from far to near, so the nearest one wins
        }
        return due;
    }
}
