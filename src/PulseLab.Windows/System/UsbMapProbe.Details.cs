using System.Runtime.InteropServices;
using PulseLab.Windows.Devices;

namespace PulseLab.Windows.System;

public static partial class UsbMapProbe
{
    public static async Task<MouseDetails> InspectMouse(MouseDeviceInfo mouse)
    {
        var usb = IdentifyCore(mouse, true);
        var details = new MouseDetails(null, null, null, null, null, null, usb.Revision, usb.BcdDevice,
            usb.Port?.LinkSpeed, usb.Port?.PollingHz, null, null);
        var parts = mouse.RawPath.Split('#');
        if (parts.Length < 4 || !parts[0].EndsWith(@"\HID", StringComparison.OrdinalIgnoreCase)) return details;
        string instance = $@"HID\{parts[1]}\{parts[2]}";
        if (!TryLocate(instance, out uint node)) return details;

        var key = new PropertyKey(new("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), 2);
        uint size = 16;
        if (CM_Get_DevNode_PropertyW(node, ref key, out uint type, out Guid container, ref size, 0) == 0
            && size == 16 && type == 13 && container != Guid.Empty && container != new Guid("00000000-0000-0000-ffff-ffffffffffff"))
            details = details with { Container = container };
        for (int i = 0; i < 12 && CM_Get_Parent(out uint parent, node, 0) == 0; i++)
        {
            node = parent;
            string? id = GetDeviceId(node);
            if (id == null) break;
            if (Transport(id) is not string transport) continue;
            details = details with { Connection = transport };
            break;
        }

        // The Raw Input name can be a mouse interface. Resolve its HID interface on the very same devnode.
        Guid hid = new("4d1e55b2-f16f-11cf-88cb-001111000030");
        char[] buffer = new char[4096];
        if (CM_Get_Device_Interface_ListW(ref hid, instance, buffer, (uint)buffer.Length, 0) == 0 &&
            new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries) is [string path])
            details = HidRevision.Inspect(path, details);
        if (details is { Connection: "Bluetooth LE", Container: Guid match, BatteryPercent: null })
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                if (await BluetoothBattery.Read(match, deadline.Token) is int percent)
                    details = details with { BatteryPercent = percent, BatterySource = "Bluetooth LE · 180F/2A19" };
            }
            catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or InvalidOperationException
                or ArgumentException or IOException or OperationCanceledException or NotSupportedException) { }
        }
        return details;
    }

    internal static string? Transport(string parentId) => parentId.Split('\\')[0].ToUpperInvariant() switch
    {
        "BTHLE" or "BTHLEDEVICE" => "Bluetooth LE",
        "BTHENUM" => "Bluetooth",
        "USB" => "USB",
        _ => null,
    };

    /// <summary>The product string of the device itself (DEVPKEY_Device_BusReportedDeviceDesc).</summary>
    private static string? ReportedName(uint node)
    {
        var key = new PropertyKey(new("540b947e-8b40-45bc-a8a2-6a0b894cbda2"), 4);
        char[] text = new char[256];
        uint size = (uint)(text.Length * sizeof(char));
        if (CM_Get_DevNode_PropertyText(node, ref key, out uint type, text, ref size, 0) != 0 || type != 18) return null;
        string name = new string(text, 0, (int)size / sizeof(char)).TrimEnd('\0').Trim();
        return name.Length > 0 ? name : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct PropertyKey(Guid Id, uint Pid);

    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_DevNode_PropertyW(uint node, ref PropertyKey key, out uint type,
        out Guid value, ref uint size, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_DevNode_PropertyW")]
    private static extern uint CM_Get_DevNode_PropertyText(uint node, ref PropertyKey key, out uint type,
        [Out] char[] value, ref uint size, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_Interface_ListW(ref Guid guid, string device, [Out] char[] buffer, uint size, uint flags);
}
