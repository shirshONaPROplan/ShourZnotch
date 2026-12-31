using Microsoft.Win32;

namespace ShourZnotch.Core;

/// Start with Windows: HKCU Run value "ShourZnotch". Written only when the user flips the switch in Settings.
static class Autostart
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = "ShourZnotch";

    public static bool IsEnabled
    {
        get
        {
            using var run = Registry.CurrentUser.OpenSubKey(Key);
            return run?.GetValue(Name) != null;
        }
    }

    public static void Set(bool enabled) => Log.Try("start with Windows", () =>
    {
        using var run = Registry.CurrentUser.CreateSubKey(Key);
        if (enabled) run.SetValue(Name, $"\"{Environment.ProcessPath}\"");
        else run.DeleteValue(Name, false);
    });
}
