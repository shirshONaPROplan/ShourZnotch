using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace ShourZnotch.Core;

/// Whether decorative motion (music bars, Claude's dots and pulse) may run. The island's own shape always moves.
public static class Decor
{
    /// Revit or D5 is open, or Windows memory is over 85%.
    public static bool Light { get; private set; }
    static bool _hover, _locked;

    /// True when the decorations should hold still: screen locked, or light mode with the pointer elsewhere.
    public static bool Still => _locked || (Light && !_hover);
    /// Raised on the UI thread when Still changes.
    public static event Action? Changed;
    public static bool Locked => _locked;

    public static void SetLight(bool light) => Change(() => Light = light);
    public static void SetHover(bool hover) => Change(() => _hover = hover);
    public static void SetLocked(bool locked) => Change(() => _locked = locked);

    static void Change(Action set)
    {
        var before = (Still, _locked);
        set();
        if (before != (Still, _locked)) Changed?.Invoke();
    }

    /// Runs a decorative timer only while its element is on screen and motion is allowed.
    /// inLightMode: it goes on in light mode (the element slows itself down) and stops only for a locked screen.
    public static void Animate(FrameworkElement element, DispatcherTimer timer, bool inLightMode = false)
    {
        void Sync()
        {
            if (element.IsLoaded && element.IsVisible && !(inLightMode ? _locked : Still)) timer.Start();
            else timer.Stop();
        }
        element.Loaded += (_, _) => { Changed -= Sync; Changed += Sync; Sync(); };
        element.Unloaded += (_, _) => { if (element.IsLoaded) return; Changed -= Sync; timer.Stop(); };
        element.IsVisibleChanged += (_, _) => Sync();
    }
}

/// Every 5 s: should ShourZnotch be in light mode?
sealed class PerfMonitor : IDisposable
{
    public const double CommitLimit = 85;

    readonly DispatcherTimer _timer = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(5) };
    bool _checking;

    // test seams
    internal Func<IEnumerable<string>> Watched = () => new[] { "Revit", "D5Lite", "D5LiteWorkflowCli", "d5_immerse", "d5_render" };
    internal Func<IReadOnlyList<string>, bool> AnyRunning = IsAnyRunning;
    internal Func<double> CommitPercent = () => Usage.CommitPercent();

    public PerfMonitor() => _timer.Tick += async (_, _) =>
    {
        if (_checking) return;
        _checking = true;
        try
        {
            var names = Watched().ToList();
            bool light = await Task.Run(() => Decide(names));
            Apply(light);
        }
        catch (Exception ex) { Log.Write($"Light mode check: {ex.Message}"); }
        finally { _checking = false; }
    };

    public event Action<bool>? LightChanged;

    public void Start() { _timer.Start(); Apply(Decide(Watched().ToList())); }

    // once on, memory has to fall further before it goes off again, or it flickers around the limit
    internal bool Decide(IReadOnlyList<string> names) => AnyRunning(names) || CommitPercent() > (Decor.Light ? CommitLimit - 5 : CommitLimit);

    internal void Apply(bool light)
    {
        if (light == Decor.Light) return;
        Decor.SetLight(light);
        LightChanged?.Invoke(light);
    }

    static bool IsAnyRunning(IReadOnlyList<string> names) => ProcessList.AnyRunning(names);

    public void Dispose() => _timer.Stop();
}

/// Is one of these programs running? Reads Windows' process list into one small struct, so that asking every
/// 5 seconds leaves nothing behind to collect.
static unsafe class ProcessList
{
    public static bool AnyRunning(IReadOnlyList<string> names)
    {
        nint snapshot = CreateToolhelp32Snapshot(2 /* processes */, 0);
        if (snapshot == -1) return false;
        try
        {
            var entry = new Entry { Size = (uint)sizeof(Entry) };
            for (bool more = Process32FirstW(snapshot, ref entry); more; more = Process32NextW(snapshot, ref entry))
            {
                var file = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(entry.ExeFile);
                if (file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) file = file[..^4];
                for (int i = 0; i < names.Count; i++)
                    if (file.Equals(names[i], StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
        finally { CloseHandle(snapshot); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]   // without this the name is read as ANSI
    struct Entry
    {
        public uint Size, Usage, ProcessId;
        public nuint DefaultHeapId;
        public uint ModuleId, Threads, ParentProcessId;
        public int BasePriority;
        public uint Flags;
        public fixed char ExeFile[260];
    }

    [DllImport("kernel32.dll")] static extern nint CreateToolhelp32Snapshot(uint flags, uint processId);
    [DllImport("kernel32.dll")] static extern bool Process32FirstW(nint snapshot, ref Entry entry);
    [DllImport("kernel32.dll")] static extern bool Process32NextW(nint snapshot, ref Entry entry);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint handle);
}

/// Processor time and memory of a process, as Task Manager counts them.
static class Usage
{
    public readonly record struct Sample(TimeSpan Processor, double CommittedMb, double PrivateWorkingSetMb);

    public static Sample Of(Process process)
    {
        process.Refresh();
        var counters = new Counters { Size = (uint)Marshal.SizeOf<Counters>() };
        bool ok = GetProcessMemoryInfo(process.Handle, ref counters, counters.Size);
        return new Sample(process.TotalProcessorTime, process.PrivateMemorySize64 / 1048576.0,
            ok ? (double)counters.PrivateWorkingSetSize / 1048576.0 : process.WorkingSet64 / 1048576.0);
    }

    /// Share of the whole processor, 0-100, between two samples.
    public static double Percent(TimeSpan processor, TimeSpan wall) =>
        wall <= TimeSpan.Zero ? 0 : 100 * processor.TotalMilliseconds / wall.TotalMilliseconds / Environment.ProcessorCount;

    public static double CommitPercent()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (!GlobalMemoryStatusEx(ref status) || status.TotalPageFile == 0) return 0;
        return 100.0 * (status.TotalPageFile - status.AvailPageFile) / status.TotalPageFile;
    }

    /// --perf: watches the running ShourZnotch (this same program file) and writes one line every 5 s, then a summary.
    public static int Log10Minutes(string file, double minutes)
    {
        var me = Environment.ProcessPath;
        var target = Process.GetProcessesByName("ShourZnotch")
            .FirstOrDefault(p => p.Id != Environment.ProcessId && string.Equals(p.MainModule?.FileName, me, StringComparison.OrdinalIgnoreCase));
        if (target == null) { File.WriteAllText(file, "No running ShourZnotch to measure. Start it first." + Environment.NewLine); return 1; }

        var inv = CultureInfo.InvariantCulture;
        var lines = new List<string> { "time,cpu_percent_of_processor,committed_mb,private_working_set_mb" };
        var cpu = new List<double>(); var committed = new List<double>(); var working = new List<double>();
        var clock = Stopwatch.StartNew();
        var last = Of(target); var at = clock.Elapsed;
        while (clock.Elapsed < TimeSpan.FromMinutes(minutes) && !target.HasExited)
        {
            Thread.Sleep(5000);
            if (target.HasExited) break;
            var now = Of(target); var t = clock.Elapsed;
            double percent = Percent(now.Processor - last.Processor, t - at);
            cpu.Add(percent); committed.Add(now.CommittedMb); working.Add(now.PrivateWorkingSetMb);
            lines.Add(string.Format(inv, "{0:HH:mm:ss},{1:0.000},{2:0.0},{3:0.0}", DateTime.Now, percent, now.CommittedMb, now.PrivateWorkingSetMb));
            last = now; at = t;
            File.WriteAllLines(file, lines);
        }
        if (cpu.Count > 0)
            lines.Add(string.Format(inv, "summary,cpu avg {0:0.000}% max {1:0.000}%,committed avg {2:0.0} max {3:0.0} growth {4:0.0},private working set avg {5:0.0} max {6:0.0}",
                cpu.Average(), cpu.Max(), committed.Average(), committed.Max(), committed[^1] - committed[0], working.Average(), working.Max()));
        File.WriteAllLines(file, lines);
        return 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Counters
    {
        public uint Size, PageFaultCount;
        public nuint PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage,
            QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage, PrivateUsage,
            PrivateWorkingSetSize;
        public ulong SharedCommitUsage;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("psapi.dll")] static extern bool GetProcessMemoryInfo(nint process, ref Counters counters, uint size);
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
