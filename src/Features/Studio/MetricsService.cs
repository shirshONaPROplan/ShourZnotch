using System.Diagnostics;
using System.Runtime.InteropServices;
using ShourZnotch.Core;

namespace ShourZnotch.Features.Studio;

/// Bytes. GpuTotal 0 = no NVIDIA adapter or no reading.
public readonly record struct MemoryReading(double CommitUsed, double CommitLimit, double GpuUsed, double GpuTotal)
{
    public double CommitPercent => CommitLimit > 0 ? CommitUsed / CommitLimit * 100 : 0;
    public double CommitFree => Math.Max(0, CommitLimit - CommitUsed);
    public double GpuPercent => GpuTotal > 0 ? GpuUsed / GpuTotal * 100 : 0;
}

public sealed record WatchedProgram(string Name, double PrivateBytes);

/// Read-only measurements. Nothing here changes any setting.
static class MetricsReader
{
    /// Committed memory and physical memory, in bytes.
    public static (double CommitUsed, double CommitLimit, double PhysicalUsed, double PhysicalTotal) Memory()
    {
        var info = new StudioInterop.PerformanceInformation();
        int size = Marshal.SizeOf<StudioInterop.PerformanceInformation>();
        info.Size = size;
        if (!StudioInterop.GetPerformanceInfo(ref info, size)) return default;
        double page = info.PageSize;
        return (info.CommitTotal * page, info.CommitLimit * page,
                (info.PhysicalTotal - info.PhysicalAvailable) * page, info.PhysicalTotal * page);
    }

    /// The program using the most memory, all its processes together.
    public static WatchedProgram? Largest()
    {
        var sums = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
            using (process)
            {
                try { sums[process.ProcessName] = sums.GetValueOrDefault(process.ProcessName) + process.PrivateMemorySize64; }
                catch (InvalidOperationException) { }
            }
        return sums.Count == 0 ? null : sums.OrderByDescending(s => s.Value).Select(s => new WatchedProgram(s.Key, s.Value)).First();
    }

    /// The watched programs that are running, by exact process name, with their private (committed) bytes added up.
    public static IReadOnlyList<WatchedProgram> Running(IEnumerable<string> names)
    {
        var found = new List<WatchedProgram>();
        foreach (var name in names)
        {
            if (string.IsNullOrWhiteSpace(name)) continue;
            var processes = Process.GetProcessesByName(name.Trim());
            if (processes.Length == 0) continue;
            double bytes = 0;
            foreach (var p in processes)
            {
                try { bytes += p.PrivateMemorySize64; } catch (InvalidOperationException) { }
                p.Dispose();
            }
            found.Add(new WatchedProgram(name.Trim(), bytes));
        }
        return found;
    }
}

/// Dedicated memory of the NVIDIA adapter through a PDH query. Owned and used by one thread at a time.
/// It reads Windows' own counters, so it does not wake the graphics chip the way nvidia-smi can.
sealed class GpuMemoryReader : IDisposable
{
    nint _query, _counter;
    bool _tried;

    public double Total { get; private set; }

    public double Used()
    {
        if (!_tried) Open();
        if (_query == 0 || StudioInterop.PdhCollectQueryData(_query) != 0) return 0;
        return StudioInterop.PdhGetFormattedCounterValue(_counter, StudioInterop.PDH_FMT_DOUBLE, 0, out var value) == 0 && value.Status is 0 or 1
            ? value.Double : 0;
    }

    void Open()
    {
        _tried = true;
        // the adapter id changes after a restart, so it is looked up each time ShourZnotch starts
        if (StudioInterop.FindNvidia() is not { } nvidia) return;
        if (StudioInterop.PdhOpenQueryW(null, 0, out var query) != 0) return;
        if (StudioInterop.PdhAddEnglishCounterW(query, $@"\GPU Adapter Memory({nvidia.Luid}_phys_0)\Dedicated Usage", 0, out _counter) != 0)
        {
            StudioInterop.PdhCloseQuery(query);
            return;
        }
        _query = query;
        Total = nvidia.Bytes;
    }

    public void Dispose()
    {
        if (_query != 0) StudioInterop.PdhCloseQuery(_query);
        _query = 0;
    }
}
