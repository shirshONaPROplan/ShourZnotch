using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ShourZnotch.Core;
using ShourZnotch.Features.Studio;

// The folder is called System; the namespace is not, because "ShourZnotch.Features.System" would hide .NET's
// System namespace from every other feature.
namespace ShourZnotch.Features.Computer;

static class ComputerAlerts
{
    /// The usual short alert (2.5 s): symbol and words on the left, a value on the right.
    public static IslandAlert Wide(string key, string glyph, string label, string? value, Color tint, int priority = 0)
    {
        var brush = Theme.Freeze(tint);
        return new IslandAlert
        {
            Key = key,
            Tint = tint,
            Priority = priority,
            Leading = () => Label(Theme.Icon(glyph, 16, brush), label),
            Trailing = () =>
            {
                var text = Theme.Number(value ?? "", 14, FontWeights.SemiBold, brush);
                text.MaxWidth = 150;
                return text;
            },
        };
    }

    public static StackPanel Label(FrameworkElement icon, string label)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(icon);
        var text = Theme.Text(label, 14, FontWeights.SemiBold);
        text.Margin = new Thickness(8, 0, 0, 0);
        text.MaxWidth = 170;
        row.Children.Add(text);
        return row;
    }
}

[StructLayout(LayoutKind.Sequential)]
struct PowerStatus
{
    public byte AcLine, BatteryFlag, Percent, SystemFlag;
    public int LifeTime, FullLifeTime;

    [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out PowerStatus status);

    public static PowerStatus? Read() => GetSystemPowerStatus(out var s) ? s : null;
    public readonly bool Plugged => AcLine == 1;
    public readonly bool HasBattery => (BatteryFlag & 128) == 0 && Percent <= 100;
    public readonly bool Charging => BatteryFlag != 255 && (BatteryFlag & 8) != 0;
}

/// Windows power-setting notifications arriving at the island window. Register on the UI thread.
/// The first message after registering is the current value, not a change.
sealed class PowerSettingListener : IDisposable
{
    IDisposable? _hook;
    nint _registration;

    public bool Registered => _registration != 0;

    public PowerSettingListener(IIslandHost island, Guid setting, Action<int> value)
    {
        // the hook goes in first: the current value is posted as soon as we register
        _hook = island.AddMessageHook((message, wParam, lParam) =>
        {
            if (message != StudioInterop.WM_POWERBROADCAST || wParam != StudioInterop.PBT_POWERSETTINGCHANGE || lParam == 0) return;
            var data = Marshal.PtrToStructure<StudioInterop.PowerBroadcastSetting>(lParam);
            if (data.Setting == setting && data.Length >= 4) value(data.Data);
        });
        if (island.Hwnd != 0) _registration = StudioInterop.RegisterPowerSettingNotification(island.Hwnd, ref setting, 0);
    }

    public void Dispose()
    {
        if (_registration != 0) StudioInterop.UnregisterPowerSettingNotification(_registration);
        _registration = 0;
        _hook?.Dispose();
        _hook = null;
    }
}
