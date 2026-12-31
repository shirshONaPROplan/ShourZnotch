using System.Runtime.InteropServices;

namespace ShourZnotch.Core;

/// How long the keyboard and mouse have been still.
static class UserIdle
{
    public static TimeSpan Time()
    {
        var info = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        if (!GetLastInputInfo(ref info)) return TimeSpan.Zero;
        // unsigned, so that it stays right when the millisecond counter wraps round
        return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.Time));
    }

    [StructLayout(LayoutKind.Sequential)] struct LastInput { public uint Size, Time; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput info);
}
