using System.Runtime.InteropServices;

namespace ShourZnotch.Features.Studio;

static class StudioInterop
{
    // ---- commit charge ----
    [StructLayout(LayoutKind.Sequential)]
    public struct PerformanceInformation
    {
        public int Size; public nint CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable, SystemCache, KernelTotal, KernelPaged, KernelNonpaged, PageSize;
        public int HandleCount, ProcessCount, ThreadCount;
    }
    [DllImport("kernel32.dll", EntryPoint = "K32GetPerformanceInfo", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] public static extern bool GetPerformanceInfo(ref PerformanceInformation info, int size);

    // ---- PDH ----
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] public static extern int PdhOpenQueryW(string? source, nint user, out nint query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] public static extern int PdhAddEnglishCounterW(nint query, string path, nint user, out nint counter);
    [DllImport("pdh.dll")] public static extern int PdhCollectQueryData(nint query);
    [DllImport("pdh.dll")] public static extern int PdhGetFormattedCounterValue(nint counter, int format, nint type, out PdhValue value);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] public static extern int PdhGetFormattedCounterArrayW(nint counter, int format, ref int bytes, out int count, nint buffer);
    [DllImport("pdh.dll")] public static extern int PdhCloseQuery(nint query);
    public const int PDH_FMT_DOUBLE = 0x200, PDH_MORE_DATA = unchecked((int)0x800007D2);
    [StructLayout(LayoutKind.Explicit, Size = 16)] public struct PdhValue { [FieldOffset(0)] public int Status; [FieldOffset(8)] public double Double; }
    [StructLayout(LayoutKind.Sequential)] public struct PdhItem { public nint Name; public PdhValue Value; }

    /// All instances of a wildcard counter, after PdhCollectQueryData.
    public static List<(string Name, double Value)> ReadArray(nint counter)
    {
        var list = new List<(string, double)>(); int bytes = 0;
        if (PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, ref bytes, out _, 0) != PDH_MORE_DATA || bytes == 0) return list;
        nint buffer = Marshal.AllocHGlobal(bytes);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, ref bytes, out int count, buffer) != 0) return list;
            int stride = Marshal.SizeOf<PdhItem>();
            for (int i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<PdhItem>(buffer + i * stride);
                if (item.Value.Status is 0 or 1) list.Add((Marshal.PtrToStringUni(item.Name) ?? "", item.Value.Double));
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
        return list;
    }

    // ---- DXGI: which adapter is the NVIDIA one ----
    [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IDXGIFactory1 factory);
    [ComImport, Guid("770AAE78-F26F-4DBA-A829-253C83D1B387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDXGIFactory1
    {
        void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
        void EnumAdapters(); void MakeWindowAssociation(); void GetWindowAssociation(); void CreateSwapChain(); void CreateSoftwareAdapter();
        [PreserveSig] int EnumAdapters1(int index, [MarshalAs(UnmanagedType.Interface)] out IDXGIAdapter1 adapter);
    }
    [ComImport, Guid("29038F61-3839-4626-91FD-086879011A05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDXGIAdapter1
    {
        void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
        void EnumOutputs(); void GetDesc(); void CheckInterfaceSupport();
        [PreserveSig] int GetDesc1(out AdapterDesc desc);
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct AdapterDesc
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public int VendorId, DeviceId, SubSysId, Revision;
        public nint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint LuidLow; public int LuidHigh; public int Flags;
    }

    /// PDH instance prefix ("luid_0x00000000_0x0001406E") and dedicated bytes of the first NVIDIA adapter; null if none.
    public static (string Luid, long Bytes, string Name)? FindNvidia()
    {
        var iid = typeof(IDXGIFactory1).GUID;
        if (CreateDXGIFactory1(ref iid, out var factory) != 0) return null;
        try
        {
            for (int i = 0; factory.EnumAdapters1(i, out var adapter) == 0; i++)
            {
                adapter.GetDesc1(out var d); Marshal.ReleaseComObject(adapter);
                if (d.VendorId == 0x10DE) return ($"luid_0x{d.LuidHigh:X8}_0x{d.LuidLow:X8}", d.DedicatedVideoMemory, d.Description);
            }
        }
        finally { Marshal.ReleaseComObject(factory); }
        return null;
    }

    // ---- brightness through the active power plan (what the Windows slider changes) ----
    public static readonly Guid SubVideo = new("7516B95F-F776-4464-8C53-06167F40CC99");
    public static readonly Guid VideoBrightness = new("ADED5E82-B909-4619-9949-F5D71DAC0BCB");
    [DllImport("powrprof.dll")] public static extern int PowerGetActiveScheme(nint root, out nint scheme);
    [DllImport("powrprof.dll")] public static extern int PowerReadACValueIndex(nint root, nint scheme, ref Guid sub, ref Guid setting, out int value);
    [DllImport("powrprof.dll")] public static extern int PowerReadDCValueIndex(nint root, nint scheme, ref Guid sub, ref Guid setting, out int value);
    [DllImport("powrprof.dll")] public static extern int PowerWriteACValueIndex(nint root, nint scheme, ref Guid sub, ref Guid setting, int value);
    [DllImport("powrprof.dll")] public static extern int PowerWriteDCValueIndex(nint root, nint scheme, ref Guid sub, ref Guid setting, int value);
    [DllImport("powrprof.dll")] public static extern int PowerSetActiveScheme(nint root, nint scheme);
    [DllImport("kernel32.dll")] public static extern nint LocalFree(nint p);
    [DllImport("user32.dll", SetLastError = true)] public static extern nint RegisterPowerSettingNotification(nint hwnd, ref Guid setting, int flags); // flags 0 = window
    [DllImport("user32.dll")] public static extern bool UnregisterPowerSettingNotification(nint handle);
    public const int WM_POWERBROADCAST = 0x218, PBT_POWERSETTINGCHANGE = 0x8013;
    /// lParam of PBT_POWERSETTINGCHANGE; for VideoBrightness Data is 0..100.
    [StructLayout(LayoutKind.Sequential, Pack = 4)] public struct PowerBroadcastSetting { public Guid Setting; public int Length; public int Data; }
}