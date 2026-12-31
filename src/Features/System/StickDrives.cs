using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Windows.Devices.Enumeration;

namespace ShourZnotch.Features.Computer;

/// A USB stick that is in now: its drive letter, what it is called, and the device Windows would remove.
public sealed record Stick(char Letter, string Name, string Device);

/// Finding USB sticks and removing them safely. It starts from the drives, so a mouse, a radio or a hard drive can
/// never be offered. It only ever asks Windows to remove a device; it never forces or dismounts anything.
static class StickDrives
{
    /// Removable, ready, on the USB bus, not Windows' own drive. External hard drives are "fixed" and stay out.
    public static List<Stick> Find()
    {
        var found = new List<Stick>();
        var system = char.ToUpperInvariant(Environment.SystemDirectory[0]);
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                var letter = char.ToUpperInvariant(drive.Name[0]);
                if (drive.DriveType != DriveType.Removable || !drive.IsReady || letter == system) continue;
                using var volume = Open($@"\\.\{letter}:");
                if (volume.IsInvalid || !OnUsb(volume) || Number(volume) is not { } number) continue;
                if (DeviceOfDisk(number) is not { } device) continue;
                var label = drive.VolumeLabel is { Length: > 0 } l ? l : "USB stick";
                found.Add(new Stick(letter, label, device));
            }
            catch (IOException) { }                       // taken out while we looked
            catch (UnauthorizedAccessException) { }
        }
        return found;
    }

    /// True if Windows removed it: it is then safe to pull out. False: something still has a file open.
    public static bool Eject(Stick stick)
    {
        if (CM_Locate_DevNodeW(out uint node, stick.Device, 0) != 0) return false;
        // asking for the name of whoever refuses also keeps Windows from showing a dialog of its own
        var who = new StringBuilder(260);
        return CM_Request_Device_EjectW(node, out int veto, who, who.Capacity, 0) == 0 && veto == 0;
    }

    /// The USB device a disk number belongs to: the first one above the disk that Windows calls removable.
    static string? DeviceOfDisk(int number)
    {
        const string disks = "System.Devices.InterfaceClassGuid:=\"{53F56307-B6BF-11D0-94F2-00A0C91EFB8B}\""
            + " AND System.Devices.InterfaceEnabled:=System.StructuredQueryType.Boolean#True";
        var all = DeviceInformation.FindAllAsync(disks, new[] { UsbNames.InstanceId }, DeviceInformationKind.DeviceInterface)
            .AsTask().GetAwaiter().GetResult();
        foreach (var disk in all)
        {
            using var handle = Open(disk.Id);
            if (handle.IsInvalid || Number(handle) != number) continue;
            if (!disk.Properties.TryGetValue(UsbNames.InstanceId, out var v) || v is not string instance) continue;
            if (CM_Locate_DevNodeW(out uint node, instance, 0) != 0) continue;
            for (int up = 0; up < 4; up++)
            {
                if (CM_Get_DevNode_Status(out uint status, out _, node, 0) != 0) break;
                var id = new StringBuilder(400);
                if (CM_Get_Device_IDW(node, id, id.Capacity, 0) != 0) break;
                if ((status & 0x4000 /* DN_REMOVABLE */) != 0)
                    // only ever a single USB device: never a hub, and nothing that is not USB
                    return id.ToString().StartsWith(@"USB\VID_", StringComparison.OrdinalIgnoreCase) ? id.ToString() : null;
                if (CM_Get_Parent(out node, node, 0) != 0) break;
            }
        }
        return null;
    }

    static SafeFileHandle Open(string path) => CreateFileW(path, 0 /* ask only */, 3 /* share read and write */, 0, 3 /* open existing */, 0, 0);

    static bool OnUsb(SafeFileHandle handle)
    {
        var query = new byte[12];                       // the device property, the standard query
        var answer = new byte[1024];
        return DeviceIoControl(handle, 0x002D1400, query, query.Length, answer, answer.Length, out int got, 0)
            && got >= 32 && BitConverter.ToInt32(answer, 28) == 7 /* USB */;
    }

    static int? Number(SafeFileHandle handle)
    {
        var answer = new byte[12];
        return DeviceIoControl(handle, 0x002D1080, null, 0, answer, answer.Length, out int got, 0) && got >= 8
            ? BitConverter.ToInt32(answer, 4) : null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint creation, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[]? input, int inputSize, byte[] output, int outputSize, out int returned, nint overlapped);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Locate_DevNodeW(out uint node, string id, uint flags);
    [DllImport("cfgmgr32.dll")] static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint node, uint flags);
    [DllImport("cfgmgr32.dll")] static extern int CM_Get_Parent(out uint parent, uint node, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_IDW(uint node, StringBuilder id, int length, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Request_Device_EjectW(uint node, out int veto, StringBuilder name, int length, uint flags);
}
