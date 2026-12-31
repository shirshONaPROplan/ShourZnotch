using Windows.Devices.Enumeration;

namespace ShourZnotch.Features.Computer;

/// What Windows knows about a USB device's name.
static class UsbNames
{
    /// Every USB device that is plugged in now (one for each physical device, not for each thing it does).
    public const string Selector = "System.Devices.InterfaceClassGuid:=\"{A5DCBF10-6530-11D2-901F-00C04FB951ED}\""
        + " AND System.Devices.InterfaceEnabled:=System.StructuredQueryType.Boolean#True";
    public const string InstanceId = "System.Devices.DeviceInstanceId";
    const string Reported = "{540b947e-8b40-45bc-a8a2-6a0b894cbda2} 4";     // the name the device gives itself

    /// The device's own name ("SanDisk Ultra"), else what Windows calls it, else "USB device".
    public static async Task<string> Read(string instanceId)
    {
        var device = await DeviceInformation.CreateFromIdAsync(instanceId, new[] { Reported }, DeviceInformationKind.Device);
        return Pick(device.Properties.TryGetValue(Reported, out var own) ? own as string : null, device.Name);
    }

    public static string Pick(string? reported, string? windows)
    {
        var name = string.IsNullOrWhiteSpace(reported) ? windows : reported;
        return string.IsNullOrWhiteSpace(name) ? "USB device" : name.Replace('_', ' ').Trim();
    }
}
