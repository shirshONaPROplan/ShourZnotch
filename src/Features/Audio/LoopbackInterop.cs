using System.Runtime.InteropServices;

namespace ShourZnotch.Features.Audio;

/// The parts of Windows' audioclient.h used to listen to what the speakers are playing.
/// The method order is the order Windows expects; do not reorder.
[ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioClient
{
    [PreserveSig] int Initialize(int shareMode, int streamFlags, long bufferDuration, long periodicity, nint format, nint sessionGuid);
    [PreserveSig] int GetBufferSize(out uint frames);
    [PreserveSig] int GetStreamLatency(out long latency);
    [PreserveSig] int GetCurrentPadding(out uint frames);
    [PreserveSig] int IsFormatSupported(int shareMode, nint format, out nint closest);
    [PreserveSig] int GetMixFormat(out nint format);                                // free with CoTaskMemFree
    [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
    [PreserveSig] int Start();
    [PreserveSig] int Stop();
    [PreserveSig] int Reset();
    [PreserveSig] int SetEventHandle(nint handle);
    [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
}

[ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioCaptureClient
{
    [PreserveSig] int GetBuffer(out nint data, out uint frames, out uint flags, nint devicePosition, nint qpcPosition);
    [PreserveSig] int ReleaseBuffer(uint frames);
    [PreserveSig] int GetNextPacketSize(out uint frames);
}

/// Reads a WAVEFORMATEX, the description of the sound Windows mixes.
static class MixFormat
{
    const ushort Float = 3, Extensible = 0xFFFE;
    static readonly Guid FloatSubFormat = new("00000003-0000-0010-8000-00aa00389b71");

    /// True when the samples are 32-bit floating point, the only kind that is read.
    public static unsafe bool IsFloat32(nint format, out int channels, out int sampleRate)
    {
        var bytes = (byte*)format;
        ushort tag = *(ushort*)bytes;
        channels = *(ushort*)(bytes + 2);
        sampleRate = *(int*)(bytes + 4);
        ushort bits = *(ushort*)(bytes + 14), extra = *(ushort*)(bytes + 16);
        bool floating = tag == Float || (tag == Extensible && extra >= 22 && *(Guid*)(bytes + 24) == FloatSubFormat);
        return floating && bits == 32 && channels > 0 && sampleRate > 0;
    }
}
