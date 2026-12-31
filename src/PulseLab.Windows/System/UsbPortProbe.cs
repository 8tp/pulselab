using System.Runtime.InteropServices;
using System.Text;

namespace PulseLab.Windows.System;

/// <summary>What the parent hub reports about one port: link speed, connector kind and interrupt polling.</summary>
public sealed record UsbPortInfo(string? LinkSpeed, string? PortType, int? PollingHz, string? Model = null, string? BcdDevice = null);

/// <summary>
/// Hub port queries through USB hub IOCTLs (usbioctl.h): connection speed (EX / EX_V2),
/// user-connectable port flag (port connector properties) and interrupt endpoint polling interval
/// from the open-pipe list. Read-only; needs no administrator rights on a normal desktop.
/// </summary>
public static class UsbPortProbe
{
    private static readonly Guid UsbHubInterfaceGuid = new("f18a0e88-c30c-11d0-8815-00a0c906bed8");

    private const uint IoctlGetNodeConnectionInformationEx = 0x00220448;
    private const uint IoctlGetNodeConnectionInformationExV2 = 0x0022045C;
    private const uint IoctlGetPortConnectorProperties = 0x00220458;
    private const uint IoctlGetHubInformationEx = 0x00220454;
    private const uint FileShareReadWrite = 0x00000003;
    private const uint OpenExisting = 3;
    private const uint GenericReadWrite = 0xC0000000;
    private const uint GenericRead = 0x80000000;
    private const int ExHeaderSize = 35;
    private const int PipeInfoSize = 11;
    private const int MaxPipes = 32;

    public static UsbPortInfo Query(string hubInstanceId, int port)
    {
        if (port < 1 || string.IsNullOrWhiteSpace(hubInstanceId))
        {
            return new UsbPortInfo(null, null, null);
        }

        IntPtr handle = Open(GetHubInterfacePath(hubInstanceId));
        if (handle == InvalidHandle)
        {
            return new UsbPortInfo(null, null, null);
        }

        try
        {
            string? speed = QuerySpeed(handle, port);
            int? pollingHz = QueryPollingHz(handle, port, out string? exSpeed, out string? model, out string? revision);
            speed ??= exSpeed;
            string? portType = QueryPortType(handle, port);
            return new UsbPortInfo(speed, portType, pollingHz, model, revision);
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    /// <summary>
    /// Empty sockets a USB 2 device could use, or null when the hub does not answer. Whether a port is
    /// a socket at all comes from the mainboard's firmware, which is not always right.
    /// </summary>
    internal static int? FreePorts(string hubInstanceId)
    {
        IntPtr hub = Open(GetHubInterfacePath(hubInstanceId));
        if (hub == InvalidHandle) return null;
        try
        {
            byte[] info = new byte[128]; // USB_HUB_INFORMATION_EX: type, then the highest port number
            if (!Ask(hub, IoctlGetHubInformationEx, info)) return null;
            int free = 0, ports = BitConverter.ToUInt16(info, 4);
            for (int port = 1; port <= ports; port++)
            {
                byte[] connector = new byte[1024];
                BitConverter.TryWriteBytes(connector.AsSpan(4), (uint)connector.Length);
                // A blue socket is two ports, one for USB 2 and one for USB 3. Count the first of them.
                if (!Ask(hub, IoctlGetPortConnectorProperties, connector, port) || (connector[8] & 1) == 0 ||
                    !SupportsUsb2(hub, port) || !IsEmpty(hub, port)) continue;
                int companion = BitConverter.ToUInt16(connector, 14);
                string companionHub = Encoding.Unicode.GetString(connector, 16, connector.Length - 16).Split('\0')[0];
                if (companion == 0 || CompanionIsEmpty(hub, hubInstanceId, companionHub, companion)) free++;
            }

            return free;
        }
        finally
        {
            CloseHandle(hub);
        }
    }

    private static bool CompanionIsEmpty(IntPtr hub, string hubId, string companionHub, int port)
    {
        string id = InstanceId(companionHub);
        if (id.Length == 0 || id.Equals(hubId, StringComparison.OrdinalIgnoreCase)) return IsEmpty(hub, port);
        IntPtr other = Open(GetHubInterfacePath(id));
        if (other == InvalidHandle) return true;
        try { return IsEmpty(other, port); }
        finally { CloseHandle(other); }
    }

    private static bool SupportsUsb2(IntPtr hub, int port)
    {
        byte[] buffer = new byte[16];
        BitConverter.TryWriteBytes(buffer.AsSpan(4), 16u);
        BitConverter.TryWriteBytes(buffer.AsSpan(8), 7u);
        return Ask(hub, IoctlGetNodeConnectionInformationExV2, buffer, port) && (BitConverter.ToUInt32(buffer, 8) & 2) != 0;
    }

    private static bool IsEmpty(IntPtr hub, int port)
    {
        byte[] buffer = new byte[ExHeaderSize + PipeInfoSize * MaxPipes];
        return Ask(hub, IoctlGetNodeConnectionInformationEx, buffer, port) && BitConverter.ToInt32(buffer, 31) == 0;
    }

    private static bool Ask(IntPtr hub, uint code, byte[] buffer, int port = 0)
    {
        if (port > 0) BitConverter.TryWriteBytes(buffer, (uint)port);
        return DeviceIoControl(hub, code, buffer, (uint)buffer.Length, buffer, (uint)buffer.Length, out _, IntPtr.Zero);
    }

    private static readonly IntPtr InvalidHandle = new(-1);

    private static IntPtr Open(string? path)
    {
        if (string.IsNullOrEmpty(path)) return InvalidHandle;
        IntPtr handle = CreateFileW(path, GenericReadWrite, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        return handle != InvalidHandle ? handle
            : CreateFileW(path, GenericRead, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
    }

    private static string? QuerySpeed(IntPtr hub, int port)
    {
        byte[] buffer = new byte[16];
        BitConverter.TryWriteBytes(buffer.AsSpan(0, 4), (uint)port);
        BitConverter.TryWriteBytes(buffer.AsSpan(4, 4), 16u);
        BitConverter.TryWriteBytes(buffer.AsSpan(8, 4), 0x7u); // Usb110 | Usb200 | Usb300
        BitConverter.TryWriteBytes(buffer.AsSpan(12, 4), 0u);
        if (!DeviceIoControl(hub, IoctlGetNodeConnectionInformationExV2, buffer, (uint)buffer.Length, buffer, (uint)buffer.Length, out _, IntPtr.Zero))
        {
            return null;
        }

        uint flags = BitConverter.ToUInt32(buffer, 12);
        if ((flags & 0x4) != 0)
        {
            return "SuperSpeed+ (10 Gbps+)";
        }

        if ((flags & 0x1) != 0)
        {
            return "SuperSpeed (5 Gbps)";
        }

        uint protocols = BitConverter.ToUInt32(buffer, 8);
        // Usb200 bit set on a USB 3 capable port just means USB 2 fallback is available; the EX speed decides.
        _ = protocols;
        return null;
    }

    private static int? QueryPollingHz(IntPtr hub, int port, out string? speedText, out string? model, out string? revision)
    {
        speedText = model = revision = null;
        byte[] buffer = new byte[ExHeaderSize + (PipeInfoSize * MaxPipes)];
        BitConverter.TryWriteBytes(buffer.AsSpan(0, 4), (uint)port);
        if (!DeviceIoControl(hub, IoctlGetNodeConnectionInformationEx, buffer, (uint)buffer.Length, buffer, (uint)buffer.Length, out uint returned, IntPtr.Zero) || returned < ExHeaderSize)
        {
            return null;
        }

        byte speed = buffer[23];
        speedText = speed switch
        {
            0 => "Low-Speed (1.5 Mbps)",
            1 => "Full-Speed (12 Mbps)",
            2 => "High-Speed (480 Mbps)",
            _ => null,
        };

        int status = BitConverter.ToInt32(buffer, 31);
        if (status != 1)
        {
            return null;
        }

        // USB_NODE_CONNECTION_INFORMATION_EX begins with the port index then USB_DEVICE_DESCRIPTOR.
        if (buffer[4] == 18 && buffer[5] == 1)
        {
            model = $"{BitConverter.ToUInt16(buffer, 12):X4}{BitConverter.ToUInt16(buffer, 14):X4}";
            revision = BitConverter.ToUInt16(buffer, 16).ToString("X4");
        }

        uint pipeCount = BitConverter.ToUInt32(buffer, 27);
        int maxPipes = (int)Math.Min(pipeCount, Math.Min((uint)MaxPipes, (returned - (uint)ExHeaderSize) / PipeInfoSize));
        int? bestHz = null;
        for (int i = 0; i < maxPipes; i++)
        {
            int offset = ExHeaderSize + (i * PipeInfoSize);
            byte endpointAddress = buffer[offset + 2];
            byte attributes = buffer[offset + 3];
            byte interval = buffer[offset + 6];
            bool isInterruptIn = (attributes & 0x03) == 0x03 && (endpointAddress & 0x80) != 0;
            if (!isInterruptIn || interval == 0)
            {
                continue;
            }

            int? hz = IntervalToHz(interval, speed);
            if (hz is int value && (bestHz is null || value > bestHz.Value))
            {
                bestHz = value;
            }
        }

        return bestHz;
    }

    private static int? IntervalToHz(byte interval, byte speed)
    {
        double milliseconds;
        if (speed == 2)
        {
            // High-speed interrupt endpoints: bInterval is in microframes (125 us), expressed as 2^(bInterval-1).
            int exponent = Math.Clamp(interval - 1, 0, 15);
            milliseconds = Math.Pow(2, exponent) / 8.0;
        }
        else
        {
            // Full/low speed: bInterval is in frames (1 ms); low-speed is at most 8 ms in practice.
            milliseconds = interval;
        }

        if (milliseconds <= 0)
        {
            return null;
        }

        double hz = 1000.0 / milliseconds;
        return hz > 16000 ? 16000 : (int)Math.Round(hz, MidpointRounding.AwayFromZero);
    }

    private static string? QueryPortType(IntPtr hub, int port)
    {
        byte[] buffer = new byte[64];
        BitConverter.TryWriteBytes(buffer.AsSpan(0, 4), (uint)port);
        BitConverter.TryWriteBytes(buffer.AsSpan(4, 4), (uint)buffer.Length);
        if (!DeviceIoControl(hub, IoctlGetPortConnectorProperties, buffer, (uint)buffer.Length, buffer, (uint)buffer.Length, out _, IntPtr.Zero))
        {
            return null;
        }

        uint properties = BitConverter.ToUInt32(buffer, 8);
        return (properties & 0x1) != 0 ? "external port" : "internal port";
    }

    private static Dictionary<string, string>? _hubPaths;

    /// <summary>A hub plugged in after the first query is not in the list yet.</summary>
    internal static void ForgetHubs() => _hubPaths = null;

    private static string? GetHubInterfacePath(string hubInstanceId)
    {
        try
        {
            var paths = _hubPaths ??= LoadHubPaths();
            return paths.TryGetValue(hubInstanceId, out string? path) ? path : null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    private static Dictionary<string, string> LoadHubPaths()
    {
        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Guid guid = UsbHubInterfaceGuid;
        uint size = 0;
        if (CM_Get_Device_Interface_List_SizeW(out size, ref guid, null, 0) != 0 || size == 0 || size > 65536)
        {
            return paths;
        }

        char[] buffer = new char[size];
        if (CM_Get_Device_Interface_ListW(ref guid, null, buffer, size, 0) != 0)
        {
            return paths;
        }

        int start = 0;
        for (int i = 0; i < buffer.Length; i++)
        {
            if (buffer[i] != '\0')
            {
                continue;
            }

            if (i > start)
            {
                string path = new(buffer, start, i - start);
                if (InstanceId(path) is { Length: > 0 } instanceId) paths[instanceId] = path;
            }

            start = i + 1;
            if (start >= buffer.Length)
            {
                break;
            }
        }

        return paths;
    }

    /// <summary>"\\?\USB#VID_05E3&amp;PID_0608#5&amp;cc3f949&amp;0&amp;13#{guid}" becomes "USB\VID_05E3&amp;PID_0608\5&amp;cc3f949&amp;0&amp;13".</summary>
    internal static string InstanceId(string path)
    {
        int start = path.IndexOf("USB#", StringComparison.OrdinalIgnoreCase), end = path.IndexOf("#{", StringComparison.Ordinal);
        return start >= 0 && end > start ? path[start..end].Replace('#', '\\') : "";
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_Interface_List_SizeW(out uint length, ref Guid interfaceClassGuid, string? deviceId, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_Interface_ListW(ref Guid interfaceClassGuid, string? deviceId, [Out] char[] buffer, uint bufferLength, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(IntPtr device, uint ioControlCode, [In] byte[] inBuffer, uint inBufferSize, [Out] byte[] outBuffer, uint outBufferSize, out uint bytesReturned, IntPtr overlapped);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
