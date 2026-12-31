namespace ShourZnotch.Features.Move;

/// One day's totals: the only thing that is stored.
public sealed class MoveDay
{
    public string Date { get; set; } = "";
    public double SittingSeconds { get; set; }
    public int Breaks { get; set; }
    public double BreakSeconds { get; set; }
}

public sealed class MoveData
{
    public List<MoveDay> Days { get; set; } = new();
    /// The day on which "yesterday" was last summed up.
    public string? SummarySaid { get; set; }
}

public sealed class MoveSettings
{
    public const string Section = "move";
    public int SitMinutes { get; set; } = 30;
    public int WalkMinutes { get; set; } = 5;
    public bool EyeCue { get; set; } = true;
    public int EyeMinutes { get; set; } = 20;
}

/// How long you have been sitting, and your breaks. No clock and no OS calls: time, the age of the last key press
/// or mouse move, and whether a video or call is on are passed in.
public sealed class MoveTracker(MoveData data)
{
    public static readonly TimeSpan Present = TimeSpan.FromMinutes(2),       // input this recent = at the desk
        AwayAfter = TimeSpan.FromMinutes(4),                                  // this long without = a break
        LongestCounted = TimeSpan.FromMinutes(15),                            // most one break adds to the day's goal
        NotABreak = TimeSpan.FromHours(4),                                    // a night is not a break
        AlertAgainAfter = TimeSpan.FromMinutes(15), Snoozed = TimeSpan.FromMinutes(5),
        EyeNotNear = TimeSpan.FromMinutes(5);
    static readonly TimeSpan SelfReportCovers = TimeSpan.FromMinutes(10), LongestStep = TimeSpan.FromSeconds(30);
    const int DaysKept = 60;

    DateTime? _lastTick, _awaySince, _lockedSince, _reported, _cued;
    DateTime _snoozedUntil = DateTime.MinValue;

    /// The current sitting stretch: what a break resets.
    public TimeSpan Sitting { get; private set; }
    /// Screen time since the last eye cue.
    public TimeSpan Screen { get; private set; }
    public bool Away => _awaySince != null;
    public MoveData Data => data;

    public static string Key(DateTime day) => day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    public MoveDay Today(DateTime now)
    {
        var key = Key(now);
        var day = data.Days.Find(d => d.Date == key);
        if (day != null) return day;
        data.Days.Add(day = new MoveDay { Date = key });
        if (data.Days.Count > DaysKept) data.Days.RemoveRange(0, data.Days.Count - DaysKept);
        return day;
    }

    /// The last day before today with something in it.
    public MoveDay? Previous(DateTime now) =>
        data.Days.Where(d => string.CompareOrdinal(d.Date, Key(now)) < 0 && d.SittingSeconds >= 60).MaxBy(d => d.Date);

    public void Tick(DateTime now, TimeSpan idle, bool playing)
    {
        if (_lockedSince != null) return;
        var since = _lastTick is { } last ? now - last : TimeSpan.Zero;
        // a long silence between two ticks means the computer slept
        if (since >= AwayAfter && _lastTick is { } before) Leave(before, now);
        _lastTick = now;

        if (idle >= AwayAfter && !playing) { Leave(now - idle, now); return; }
        if (idle >= Present && !playing) return;          // neither here nor on a break yet

        Return(now - (playing ? TimeSpan.Zero : idle), now);
        var step = since > LongestStep ? TimeSpan.Zero : since;
        Sitting += step;
        Screen += step;
        Today(now).SittingSeconds += step.TotalSeconds;
    }

    public void Lock(DateTime now) => _lockedSince ??= now;

    public void Unlock(DateTime now)
    {
        if (_lockedSince is not { } locked) return;
        _lockedSince = null;
        _lastTick = now;
        if (_awaySince == null && now - locked < AwayAfter) return;      // a short lock changes nothing
        Leave(locked, now);
        Return(now, now);
    }

    void Leave(DateTime since, DateTime now)
    {
        if (_awaySince != null) return;
        _awaySince = since;
        Sitting = Screen = TimeSpan.Zero;
        _cued = null;
        _snoozedUntil = DateTime.MinValue;
        if (_reported is not { } said || now - said > SelfReportCovers) Today(now).Breaks++;
    }

    void Return(DateTime back, DateTime now)
    {
        if (_awaySince is not { } since) return;
        _awaySince = null;
        var length = back - since;
        bool counted = _reported is not { } said || now - said > SelfReportCovers;
        if (length >= NotABreak)
        {
            // a night, not a break: take back what was counted for it
            var day = Today(now);
            if (counted && day.Breaks > 0) day.Breaks--;
            return;
        }
        if (counted) Today(now).BreakSeconds += Math.Min(length.TotalSeconds, LongestCounted.TotalSeconds);
    }

    /// "I took a break": counted now, and not again if they walk off straight afterwards.
    public void TookBreak(DateTime now, TimeSpan walk)
    {
        var day = Today(now);
        day.Breaks++;
        day.BreakSeconds += walk.TotalSeconds;
        _reported = now;
        Sitting = Screen = TimeSpan.Zero;
        _cued = null;
    }

    /// Forgets the last suggestion too, so that it comes back when the snooze ends and not 15 minutes later.
    public void Snooze(DateTime now) { _snoozedUntil = now + Snoozed; _cued = null; }

    /// Time to suggest a walk? Ask Cued afterwards only if the suggestion was actually shown.
    public bool WalkDue(DateTime now, TimeSpan sitFor) =>
        !Away && Sitting >= sitFor && now >= _snoozedUntil && (_cued is not { } last || now - last >= AlertAgainAfter);

    public void Cued(DateTime now) => _cued = now;

    /// True when the eyes are due a rest; starts the next stretch either way. Not close to a walk suggestion.
    public bool EyeDue(DateTime now, TimeSpan every, TimeSpan sitFor)
    {
        if (Away || Screen < every) return false;
        Screen = TimeSpan.Zero;
        bool justCued = _cued is { } last && now - last < EyeNotNear;
        bool cueComing = Sitting < sitFor && sitFor - Sitting < EyeNotNear;
        return !justCued && !cueComing;
    }
}
