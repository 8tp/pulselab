using System.Security.Cryptography;
using System.Text.RegularExpressions;
using PulseLab.Windows.Devices;
using System.Runtime.InteropServices;
using System.Text;

namespace PulseLab.Windows.System;

public enum UsbNodeKind
{
    Controller,
    RootHub,
    Hub,
    Interface,
    Device,
}

public sealed class UsbNode
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required UsbNodeKind Kind { get; init; }
    public string Location { get; init; } = string.Empty;

    /// <summary>Windows device class, for example "HIDClass" or "MEDIA".</summary>
    public string Class { get; init; } = string.Empty;

    /// <summary>What the device says it is, in USB class codes. Separated by zero characters.</summary>
    internal string CompatibleIds { get; init; } = string.Empty;

    /// <summary>Link speed reported by the parent hub (for example "High-Speed (480 Mbps)").</summary>
    public string? LinkSpeed { get; set; }

    /// <summary>"external port", "internal port" or null when the hub did not answer.</summary>
    public string? PortType { get; set; }

    /// <summary>Fastest interrupt-IN endpoint polling rate on this device, in Hz.</summary>
    public int? PollingHz { get; set; }

    public List<UsbNode> Children { get; } = [];
}

/// <summary>
/// USB topology from the Windows device tree (cfgmgr32): PCI USB controllers, their root hubs, hubs
/// and attached devices. Port details come from the parent hub, when accessible.
/// </summary>
public static partial class UsbMapProbe
{
    private const uint FilterEnumeratorPresent = 0x1 | 0x100;
    private const uint CR_SUCCESS = 0;
    // CFGMGR32 property ids (cfgmgr32.h): CLASSUUID is 0x9, CLASS is 0x8; friendly name is 0xD.
    private const uint CM_DRP_DEVICEDESC = 0x1;
    private const uint CM_DRP_COMPATIBLEIDS = 0x3;
    private const uint CM_DRP_CLASS = 0x8;
    private const uint CM_DRP_FRIENDLYNAME = 0xD;
    private const uint CM_DRP_LOCATION_INFORMATION = 0xE;
    private const uint CM_DRP_BUSNUMBER = 0x16;
    private const uint CM_DRP_ADDRESS = 0x1d; // PCI: high word is the device, low word the function

    public static IReadOnlyList<UsbNode> Enumerate()
    {
        try
        {
            UsbPortProbe.ForgetHubs();
            var controllers = new Dictionary<string, UsbNode>(StringComparer.OrdinalIgnoreCase);
            foreach (string id in ListIds("PCI"))
            {
                if (!TryLocate(id, out uint devInst) || !string.Equals(ReadProperty(devInst, CM_DRP_CLASS), "USB", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                controllers[id] = new UsbNode
                {
                    Id = id,
                    Name = FriendlyName(devInst, id),
                    Kind = UsbNodeKind.Controller,
                    Location = FormatLocation(ReadProperty(devInst, CM_DRP_LOCATION_INFORMATION)),
                };
            }

            var usbIds = ListIds("USB").Where(id => !string.IsNullOrWhiteSpace(id)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var parentKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var usbNodes = new Dictionary<string, UsbNode>(StringComparer.OrdinalIgnoreCase);

            foreach (string id in usbIds)
            {
                if (!TryLocate(id, out uint devInst))
                {
                    continue;
                }

                string compatible = ReadProperty(devInst, CM_DRP_COMPATIBLEIDS);
                UsbNodeKind kind = Classify(id, compatible);
                usbNodes[id] = new UsbNode
                {
                    Id = id,
                    // Windows calls most devices "USB Composite Device". The device's own name says more.
                    Name = kind is UsbNodeKind.Device or UsbNodeKind.Hub && ReportedName(devInst) is { } reported ? reported : FriendlyName(devInst, id),
                    Kind = kind,
                    Class = ReadProperty(devInst, CM_DRP_CLASS),
                    CompatibleIds = compatible,
                    Location = FormatLocation(ReadProperty(devInst, CM_DRP_LOCATION_INFORMATION)),
                };

                // Walk up until we hit another USB device or a PCI controller.
                uint current = devInst;
                for (int hop = 0; hop < 16; hop++)
                {
                    if (CM_Get_Parent(out uint parent, current, 0) != CR_SUCCESS || parent == 0)
                    {
                        break;
                    }

                    string? parentId = GetDeviceId(parent);
                    if (parentId == null)
                    {
                        break;
                    }

                    if (!string.Equals(parentId, id, StringComparison.OrdinalIgnoreCase) && (usbIds.Contains(parentId) || controllers.ContainsKey(parentId)))
                    {
                        parentKeys[id] = parentId;
                        break;
                    }

                    current = parent;
                }
            }

            var roots = new List<UsbNode>();
            foreach (UsbNode node in usbNodes.Values)
            {
                if (!parentKeys.TryGetValue(node.Id, out string? parentId))
                {
                    continue;
                }

                if (usbNodes.TryGetValue(parentId, out UsbNode? parent))
                {
                    parent.Children.Add(node);
                }
                else if (controllers.TryGetValue(parentId, out UsbNode? controller))
                {
                    controller.Children.Add(node);
                }
            }

            roots.AddRange(controllers.Values);
            foreach (UsbNode root in roots)
            {
                SortRecursive(root);
                Enrich(root);
            }

            return roots;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return [];
        }
    }

    private static void Enrich(UsbNode node)
    {
        foreach (UsbNode child in node.Children)
        {
            // Devices and hubs report the port on their parent hub; query the parent hub by its instance id.
            if (node.Kind is UsbNodeKind.RootHub or UsbNodeKind.Hub && TryParsePort(child.Location, out int port))
            {
                UsbPortInfo info = UsbPortProbe.Query(node.Id, port);
                child.LinkSpeed = info.LinkSpeed;
                child.PortType = info.PortType;
                child.PollingHz = info.PollingHz;
            }

            Enrich(child);
        }
    }

    private static bool TryParsePort(string location, out int port)
    {
        port = 0;
        if (!location.StartsWith("Port ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return int.TryParse(location.AsSpan(5), out port) && port > 0;
    }

    private static void SortRecursive(UsbNode node)
    {
        node.Children.Sort(static (a, b) =>
        {
            int rank = Rank(a.Kind).CompareTo(Rank(b.Kind));
            return rank != 0 ? rank : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });

        foreach (UsbNode child in node.Children)
        {
            SortRecursive(child);
        }
    }

    private static int Rank(UsbNodeKind kind) => kind switch
    {
        UsbNodeKind.RootHub => 0,
        UsbNodeKind.Hub => 1,
        UsbNodeKind.Interface => 3,
        _ => 2,
    };

    /// <summary>By compatible id, because the driver's name for a hub depends on the Windows language.</summary>
    internal static UsbNodeKind Classify(string id, string compatibleIds)
    {
        if (id.Contains("ROOT_HUB", StringComparison.OrdinalIgnoreCase))
        {
            return UsbNodeKind.RootHub;
        }

        // "USB\USB20_HUB" and "USB\USB30_HUB" from the current driver, "USB\Class_09" from the older one.
        if (compatibleIds.Contains("_HUB", StringComparison.OrdinalIgnoreCase) || compatibleIds.Contains(@"USB\Class_09", StringComparison.OrdinalIgnoreCase))
        {
            return UsbNodeKind.Hub;
        }

        if (id.Contains("&MI_", StringComparison.OrdinalIgnoreCase))
        {
            return UsbNodeKind.Interface;
        }

        return UsbNodeKind.Device;
    }

    /// <summary>Resolve only the actual Raw Input collection, never the first matching VID/PID in the tree.</summary>
    public static (string? Identity, string? Revision) Identify(MouseDeviceInfo? mouse)
    {
        var data = IdentifyCore(mouse, false);
        return (data.Identity, data.Revision);
    }

    public static MouseRevision Describe(MouseDeviceInfo? mouse)
    {
        var usb = IdentifyCore(mouse, true);
        return mouse == null ? usb : HidRevision.Read(mouse, usb);
    }

    private static MouseRevision IdentifyCore(MouseDeviceInfo? mouse, bool queryPort)
    {
        if (mouse == null || mouse.VendorId.Length != 4 || mouse.ProductId.Length != 4) return default;
        var parts = mouse.RawPath.Split('#');
        if (parts.Length < 4 || !parts[0].EndsWith(@"\HID", StringComparison.OrdinalIgnoreCase) ||
            !TryLocate($@"HID\{parts[1]}\{parts[2]}", out uint current)) return default;
        string model = $@"USB\VID_{mouse.VendorId}&PID_{mouse.ProductId}\";
        for (int i = 0; i < 12; i++)
        {
            if (CM_Get_Parent(out uint parent, current, 0) != CR_SUCCESS) break;
            current = parent;
            string? id = GetDeviceId(current);
            if (id == null || !id.StartsWith(model, StringComparison.OrdinalIgnoreCase)) continue;
            var info = IdentityFor(id, parts[1], ReadProperty(current, 2)); // CM_DRP_HARDWAREID, MULTI_SZ
            UsbPortInfo? matched = null;
            if (queryPort && TryParsePort(FormatLocation(ReadProperty(current, CM_DRP_LOCATION_INFORMATION)), out int port)
                && CM_Get_Parent(out uint hub, current, 0) == CR_SUCCESS && GetDeviceId(hub) is string hubId)
            {
                var descriptor = UsbPortProbe.Query(hubId, port);
                if (descriptor.Model == mouse.VendorId + mouse.ProductId) matched = descriptor;
            }
            return new(info.Identity, info.Revision, matched?.BcdDevice, null, null) { Port = matched };
        }

        // Bluetooth. The collection and its instance name the paired mouse.
        return new(IdentityFor(parts[2], parts[1], "").Identity, null, null, null, null);
    }

    internal static (string Identity, string? Revision) IdentityFor(string parentId, string collection, string hardwareIds)
    {
        string identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            (parentId + "|" + collection).ToUpperInvariant())));
        Match revision = Regex.Match(hardwareIds, @"&REV_([0-9a-f]{4})(?:\x00|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return (identity, revision.Success ? revision.Groups[1].Value.ToUpperInvariant() : null);
    }

    internal static UsbRoute? Route(MouseDeviceInfo mouse)
    {
        string[] parts = mouse.RawPath.Split('#');
        if (parts.Length < 4 || !TryLocate($@"HID\{parts[1]}\{parts[2]}", out uint node) ||
            !ushort.TryParse(mouse.VendorId, global::System.Globalization.NumberStyles.HexNumber, null, out var vid) ||
            !ushort.TryParse(mouse.ProductId, global::System.Globalization.NumberStyles.HexNumber, null, out var pid)) return null;
        var ports = new List<int>();
        for (int hop = 0; hop < 16 && CM_Get_Parent(out uint parent, node, 0) == 0; hop++)
        {
            node = parent;
            string? id = GetDeviceId(node);
            if (id == null) return null;
            if (ports.Count == 0 && !id.StartsWith($@"USB\VID_{vid:X4}&PID_{pid:X4}\", StringComparison.OrdinalIgnoreCase)) continue;
            if (id.StartsWith(@"USB\ROOT_HUB", StringComparison.OrdinalIgnoreCase)) continue;
            if (id.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase))
            {
                if (ReadNumber(node, CM_DRP_BUSNUMBER) is not uint bus || ReadNumber(node, CM_DRP_ADDRESS) is not uint address || bus > 255 ||
                    (address >> 16) > 31 || (address & 65535) > 7) return null;
                ports.Reverse();
                return new(bus, address >> 16, address & 65535, vid, pid, [.. ports]);
            }
            if (!id.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase) || ports.Count == 6 ||
                !TryParsePort(FormatLocation(ReadProperty(node, CM_DRP_LOCATION_INFORMATION)), out int port)) return null;
            ports.Add(port);
        }
        return null;
    }

    /// <summary>The controller and every PCI bridge above it.</summary>
    internal static IReadOnlyList<PciStep> PciPath(string controllerId)
    {
        var path = new List<PciStep>();
        if (!TryLocate(controllerId, out uint node)) return path;
        do
        {
            Match id = PciId().Match(GetDeviceId(node) ?? "");
            if (!id.Success) break;
            if (ReadNumber(node, CM_DRP_BUSNUMBER) is not uint bus || ReadNumber(node, CM_DRP_ADDRESS) is not uint address) return [];
            path.Add(new(Convert.ToUInt16(id.Groups[1].Value, 16), Convert.ToUInt16(id.Groups[2].Value, 16), bus, address >> 16));
        }
        while (path.Count < 16 && CM_Get_Parent(out node, node, 0) == CR_SUCCESS);
        return path;
    }

    /// <summary>The closest USB node above a Raw Input mouse. Null for Bluetooth, PS/2 and virtual mice.</summary>
    internal static string? UsbParent(MouseDeviceInfo mouse)
    {
        string[] parts = mouse.RawPath.Split('#');
        if (parts.Length < 4 || !TryLocate($@"HID\{parts[1]}\{parts[2]}", out uint node)) return null;
        for (int hop = 0; hop < 12 && CM_Get_Parent(out node, node, 0) == CR_SUCCESS; hop++)
        {
            string? id = GetDeviceId(node);
            if (id == null || Transport(id) is "Bluetooth" or "Bluetooth LE") return null;
            if (id.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase)) return id;
        }

        return null;
    }

    [GeneratedRegex(@"^PCI\\VEN_([0-9A-F]{4})&DEV_([0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PciId();

    private static uint? ReadNumber(uint devInst, uint property)
    {
        byte[] data = new byte[4];
        uint size = 4;
        return CM_Get_DevNode_Registry_PropertyW(devInst, property, out uint type, data, ref size, 0) == CR_SUCCESS &&
            type == 4 && size == 4 ? BitConverter.ToUInt32(data) : null;
    }

    private static string FormatLocation(string location)
    {
        if (location.Length == 0)
        {
            return string.Empty;
        }

        // "Port_#0003.Hub_#0005" -> "Port 3"
        int portIndex = location.IndexOf("Port_#", StringComparison.OrdinalIgnoreCase);
        if (portIndex >= 0)
        {
            string rest = location[(portIndex + 6)..];
            int dot = rest.IndexOf('.');
            string number = dot >= 0 ? rest[..dot] : rest;
            if (int.TryParse(number, out int port))
            {
                return $"Port {port}";
            }
        }

        return location;
    }

    private static List<string> ListIds(string enumerator)
    {
        var result = new List<string>();
        uint length = 0;
        if (CM_Get_Device_ID_List_SizeW(out length, enumerator, FilterEnumeratorPresent) != CR_SUCCESS || length == 0)
        {
            return result;
        }

        char[] buffer = new char[length];
        if (CM_Get_Device_ID_ListW(enumerator, buffer, length, FilterEnumeratorPresent) != CR_SUCCESS)
        {
            return result;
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
                result.Add(new string(buffer, start, i - start));
            }

            start = i + 1;
            if (start >= buffer.Length)
            {
                break;
            }
        }

        return result;
    }

    private static bool TryLocate(string id, out uint devInst) => CM_Locate_DevNodeW(out devInst, id, 0) == CR_SUCCESS;

    private static string? GetDeviceId(uint devInst)
    {
        char[] buffer = new char[512];
        if (CM_Get_Device_IDW(devInst, buffer, (uint)buffer.Length, 0) != CR_SUCCESS)
        {
            return null;
        }

        int length = Array.IndexOf(buffer, '\0');
        return length < 0 ? new string(buffer) : new string(buffer, 0, length);
    }

    private static string ReadProperty(uint devInst, uint property)
    {
        uint size = 0;
        CM_Get_DevNode_Registry_PropertyW(devInst, property, out _, null, ref size, 0);
        if (size == 0 || size > 8192)
        {
            return string.Empty;
        }

        byte[] buffer = new byte[size];
        if (CM_Get_DevNode_Registry_PropertyW(devInst, property, out _, buffer, ref size, 0) != CR_SUCCESS)
        {
            return string.Empty;
        }

        return Encoding.Unicode.GetString(buffer, 0, (int)Math.Min(size, (uint)buffer.Length)).TrimEnd('\0');
    }

    private static string FriendlyName(uint devInst, string id)
    {
        string name = ReadProperty(devInst, CM_DRP_FRIENDLYNAME);
        if (string.IsNullOrWhiteSpace(name))
        {
            name = ReadProperty(devInst, CM_DRP_DEVICEDESC);
        }

        if (name.StartsWith('@'))
        {
            var builder = new StringBuilder(512);
            if (SHLoadIndirectString(name, builder, builder.Capacity, 0) == 0 && builder.Length > 0)
            {
                name = builder.ToString();
            }
            else
            {
                name = name[(name.LastIndexOf(';') + 1)..].TrimStart('@');
            }
        }

        return string.IsNullOrWhiteSpace(name) ? Unnamed(id) : name.Trim();
    }

    /// <summary>For a device that Windows has no name for. Its ID is no substitute, because it can hold a serial number.</summary>
    internal static string Unnamed(string id)
    {
        if (id.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase)) return "USB controller";
        var (vendor, product) = MouseDevices.Model(id);
        return vendor.Length == 4 && product.Length == 4 ? $"USB device {vendor}:{product}" : "USB device";
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_List_SizeW(out uint length, string filter, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_ListW(string filter, [Out] char[] buffer, uint length, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);

    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_Parent(out uint parent, uint devInst, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_IDW(uint devInst, [Out] char[] buffer, uint length, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_DevNode_Registry_PropertyW(uint devInst, uint property, out uint regDataType, [Out] byte[]? buffer, ref uint size, uint flags);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string source, StringBuilder output, int cchOut, nint reserved);
}
