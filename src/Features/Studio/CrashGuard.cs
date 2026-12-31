namespace ShourZnotch.Features.Studio;

public enum GuardLevel { Normal, Warning, Critical }

/// The warning rules of DESIGN B1, with no OS calls so they can be checked with made-up numbers.
/// Committed memory: warning at 85%, critical at 93% or under 1.5 GB left. Graphics memory: warning only, at 92% for 30 s.
/// A level needs 2 samples in a row and clears (also after 2 samples) 5 points lower.
sealed class CrashGuard
{
    public const double CommitWarn = 85, CommitCritical = 93, GpuWarn = 92, ClearBelow = 5;
    public const double CriticalFreeBytes = 1.5 * 1073741824;
    public static readonly TimeSpan GpuHold = TimeSpan.FromSeconds(30), AlertGap = TimeSpan.FromMinutes(5);

    struct Latch
    {
        public bool On;
        int _count;
        DateTime _since;

        public void Update(bool raise, bool clear, DateTime now, TimeSpan hold)
        {
            if (!(On ? clear : raise)) { _count = 0; return; }
            if (_count++ == 0) _since = now;
            if (_count >= 2 && (On || now - _since >= hold)) { On = !On; _count = 0; }
        }
    }

    Latch _warn, _critical, _gpu;
    DateTime _lastAlert = DateTime.MinValue;
    bool _told;     // the alert for the present stretch of critical has been given

    public GuardLevel Level { get; private set; }
    public GuardLevel CommitLevel => _critical.On ? GuardLevel.Critical : _warn.On ? GuardLevel.Warning : GuardLevel.Normal;
    public bool GraphicsFull => _gpu.On;

    /// Feed one sample. Returns true when the critical alert should be shown now. At most one per 5 minutes; if
    /// memory becomes critical again sooner and stays so, the alert follows as soon as the 5 minutes are over.
    public bool Sample(MemoryReading r, DateTime now)
    {
        if (r.CommitLimit > 0)
        {
            double percent = r.CommitPercent, free = r.CommitFree;
            _warn.Update(percent >= CommitWarn, percent < CommitWarn - ClearBelow, now, TimeSpan.Zero);
            // "5 points lower" for the free-space rule means another 5% of the limit has to come free
            _critical.Update(percent >= CommitCritical || free < CriticalFreeBytes,
                             percent < CommitCritical - ClearBelow && free >= CriticalFreeBytes + r.CommitLimit * ClearBelow / 100,
                             now, TimeSpan.Zero);
        }
        if (r.GpuTotal > 0)
            _gpu.Update(r.GpuPercent >= GpuWarn, r.GpuPercent < GpuWarn - ClearBelow, now, GpuHold);

        Level = _critical.On ? GuardLevel.Critical : _warn.On || _gpu.On ? GuardLevel.Warning : GuardLevel.Normal;

        if (Level != GuardLevel.Critical) { _told = false; return false; }
        if (_told || now - _lastAlert < AlertGap) return false;
        _told = true;
        _lastAlert = now;
        return true;
    }

    /// No watched program is running any more. The alert cooldown is kept.
    public void Reset()
    {
        _warn = default; _critical = default; _gpu = default;
        _told = false;
        Level = GuardLevel.Normal;
    }
}
