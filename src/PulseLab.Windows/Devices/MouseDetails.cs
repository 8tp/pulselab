using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Storage.Streams;

namespace PulseLab.Windows.Devices;

public sealed record MouseDetails(string? Connection, string? Product, string? HidVersion, string? Usage,
    string? Serial, Guid? Container, string? UsbRevision, string? BcdDevice, string? LinkSpeed,
    int? EndpointHz, int? BatteryPercent, string? BatterySource);

internal static partial class HidRevision
{
    // Only used by explicit local inspection. Serial and container never reach trace metadata.
    internal static MouseDetails Inspect(string path, MouseDetails info)
    {
        using var h = CreateFileW(path, 0, 3, 0, 3, 0, 0);
        if (h.IsInvalid) return info;
        var attr = new Attributes { Size = (uint)Marshal.SizeOf<Attributes>() };
        if (HidD_GetAttributes(h, ref attr)) info = info with { HidVersion = attr.Version.ToString("X4") };
        char[] text = new char[128];
        string? Clean()
        {
            string s = new string(text.TakeWhile(c => !char.IsControl(c)).ToArray()).Trim();
            return s.Length == 0 ? null : s;
        }
        if (HidD_GetProductString(h, text, text.Length * 2)) info = info with { Product = Clean() };
        Array.Clear(text);
        if (HidD_GetSerialNumberString(h, text, text.Length * 2)) info = info with { Serial = Clean() };
        if (!HidD_GetPreparsedData(h, out var data)) return info;
        try
        {
            if (HidP_GetCaps(data, out var caps) != Success) return info;
            info = info with { Usage = $"{caps.Page:X4}:{caps.Usage:X4}" };
            // HID Usage Tables, Generic Device Controls / Battery Strength. Never guess report IDs or units.
            ushort count = 1;
            if (caps.FeatureBytes is > 1 and <= 1024 &&
                HidP_GetSpecificValueCaps(Feature, 6, 0, 0x20, out var value, ref count, data) == Success &&
                count == 1 && value.Absolute != 0 && value.Count == 1 && value.Min == 0 && value.Max == 100)
            {
                byte[] report = new byte[caps.FeatureBytes];
                report[0] = value.Id;
                if (HidD_GetFeature(h, report, report.Length) && report[0] == value.Id &&
                    HidP_GetUsageValue(Feature, 6, value.Link, 0x20, out uint n, data, report, report.Length) == Success && n <= 100)
                    return info with { BatteryPercent = (int)n, BatterySource = "HID 0006:0020" };
            }
            return info;
        }
        finally { HidD_FreePreparsedData(data); }
    }

    private const int Success = 0x00110000, Feature = 2;

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct Caps
    {
        [FieldOffset(0)] public ushort Usage;
        [FieldOffset(2)] public ushort Page;
        [FieldOffset(8)] public ushort FeatureBytes;
    }

    [StructLayout(LayoutKind.Explicit, Size = 72)]
    private struct ValueCaps
    {
        [FieldOffset(2)] public byte Id;
        [FieldOffset(6)] public ushort Link;
        [FieldOffset(15)] public byte Absolute;
        [FieldOffset(20)] public ushort Count;
        [FieldOffset(40)] public int Min;
        [FieldOffset(44)] public int Max;
    }

    [DllImport("hid.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetSerialNumberString(SafeFileHandle h, [Out] char[] text, int length);
    [DllImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle h, out nint data);
    [DllImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_FreePreparsedData(nint data);
    [DllImport("hid.dll")]
    private static extern int HidP_GetCaps(nint data, out Caps caps);
    [DllImport("hid.dll")]
    private static extern int HidP_GetSpecificValueCaps(int type, ushort page, ushort link, ushort usage,
        out ValueCaps caps, ref ushort count, nint data);
    [DllImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetFeature(SafeFileHandle h, [In, Out] byte[] report, int len);
    [DllImport("hid.dll")]
    private static extern int HidP_GetUsageValue(int type, ushort page, ushort link, ushort usage, out uint n,
        nint data, byte[] report, int len);
}

internal static class BluetoothBattery
{
    internal static async Task<int?> Read(Guid container, CancellationToken token)
    {
        const string key = "System.Devices.ContainerId";
        string selector = GattDeviceService.GetDeviceSelectorFromUuid(GattServiceUuids.Battery);
        var services = await DeviceInformation.FindAllAsync(selector, [key]).AsTask(token);
        var matches = services.Where(s => s.IsEnabled && s.Properties.TryGetValue(key, out var value)
            && value is Guid id && id == container).ToArray();
        if (matches.Length != 1) return null;
        using var service = await GattDeviceService.FromIdAsync(matches[0].Id).AsTask(token);
        if (service == null) return null;
        var query = await service.GetCharacteristicsForUuidAsync(GattCharacteristicUuids.BatteryLevel).AsTask(token);
        if (query.Status != GattCommunicationStatus.Success || query.Characteristics.Count != 1) return null;
        var read = await query.Characteristics[0].ReadValueAsync(BluetoothCacheMode.Uncached).AsTask(token);
        if (read.Status != GattCommunicationStatus.Success || read.Value?.Length != 1) return null;
        using var reader = DataReader.FromBuffer(read.Value);
        return Percent(reader.ReadByte());
    }

    internal static int? Percent(byte n) => n <= 100 ? n : null;
}
