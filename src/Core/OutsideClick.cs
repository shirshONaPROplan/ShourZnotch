using System.Runtime.InteropServices;
using System.Windows;

namespace ShourZnotch.Core;

/// A click anywhere else closes what is open. Judged when the button comes up, so that picking a file up outside and
/// dragging it in, or selecting text elsewhere, closes nothing. Screen pixels.
sealed class OutsideClick
{
    const double Slack = 12;
    Point? _from;

    /// True when a click that began outside has ended there without having dragged.
    public bool Button(bool down, bool outside, Point at)
    {
        if (down) { _from = outside ? at : null; return false; }
        var from = _from;
        _from = null;
        return from is { } f && outside && (at - f).Length < Slack;
    }
}

/// Mouse buttons from anywhere, by raw input: asked for only while something is open, no hook, and the click still
/// goes where it was aimed.
static class RawMouse
{
    public const int WM_INPUT = 0xFF;
    const uint InputSink = 0x100, Remove = 0x1, GetInput = 0x10000003;

    [StructLayout(LayoutKind.Sequential)]
    struct Device { public ushort UsagePage, Usage; public uint Flags; public nint Target; }

    [StructLayout(LayoutKind.Sequential)]
    struct Header { public uint Type, Size; public nint Handle, WParam; }

    [StructLayout(LayoutKind.Sequential)]
    struct Mouse { public Header Header; public ushort Flags, Padding, Buttons, ButtonData; public uint Raw; public int X, Y; public uint Extra; }

    [DllImport("user32.dll")] static extern bool RegisterRawInputDevices(Device[] devices, uint count, uint size);
    [DllImport("user32.dll")] static extern uint GetRawInputData(nint input, uint command, out Mouse data, ref uint size, uint headerSize);

    public static void Watch(nint hwnd, bool on) => RegisterRawInputDevices(
        [new Device { UsagePage = 1, Usage = 2, Flags = on ? InputSink : Remove, Target = on ? hwnd : 0 }],
        1, (uint)Marshal.SizeOf<Device>());

    /// Down (true) or up (false) of the left or right button in this message; null for anything else.
    public static bool? Button(nint input)
    {
        uint size = (uint)Marshal.SizeOf<Mouse>();
        if (GetRawInputData(input, GetInput, out var data, ref size, (uint)Marshal.SizeOf<Header>()) == uint.MaxValue || data.Header.Type != 0)
            return null;
        if ((data.Buttons & 0x5) != 0) return true;
        return (data.Buttons & 0xA) != 0 ? false : null;
    }
}
