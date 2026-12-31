using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using PulseLab.Windows.Interop;

namespace PulseLab.Windows.Devices;

/// <summary>One Raw Input mouse collection as Windows sees it.</summary>
public sealed record MouseDeviceInfo(
    int Index,
    nint Handle,
    string RawPath,
    string VendorId,
    string ProductId,
    string DisplayName);

/// <summary>Enumerates Raw Input mouse devices and reads their device paths.</summary>
public static partial class MouseDevices
{
    public static IReadOnlyList<MouseDeviceInfo> Enumerate()
    {
        uint count = 0;
        uint listSize = (uint)Marshal.SizeOf<NativeMethods.RAWINPUTDEVICELIST>();
        uint result = NativeMethods.GetRawInputDeviceList(null, ref count, listSize);
        if (result == uint.MaxValue)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "GetRawInputDeviceList failed.");
        }

        if (count == 0)
        {
            return [];
        }

        var raw = new NativeMethods.RAWINPUTDEVICELIST[count];
        if (NativeMethods.GetRawInputDeviceList(raw, ref count, listSize) == uint.MaxValue)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "GetRawInputDeviceList failed.");
        }

        var devices = new List<MouseDeviceInfo>();
        for (int i = 0; i < count; i++)
        {
            if (raw[i].Type != NativeMethods.RIM_TYPEMOUSE)
            {
                continue;
            }

            string path = GetDeviceName(raw[i].Device) ?? string.Empty;
            var (vid, pid) = Model(path);
            string mi = MatchGroup(MiRegex(), path);
            string display = BuildDisplayName(devices.Count, vid, pid, mi);
            devices.Add(new MouseDeviceInfo(devices.Count, raw[i].Device, path, vid, pid, display));
        }

        return devices;
    }

    private static string? GetDeviceName(nint device)
    {
        uint chars = 0;
        uint first = NativeMethods.GetRawInputDeviceInfoW(device, NativeMethods.RIDI_DEVICENAME, 0, ref chars);
        if (first == uint.MaxValue || chars == 0)
        {
            return null;
        }

        char[] buffer = new char[chars];
        unsafe
        {
            fixed (char* p = buffer)
            {
                uint second = NativeMethods.GetRawInputDeviceInfoW(device, NativeMethods.RIDI_DEVICENAME, (nint)p, ref chars);
                if (second == uint.MaxValue)
                {
                    return null;
                }
            }
        }

        int length = 0;
        while (length < buffer.Length && buffer[length] != '\0')
        {
            length++;
        }

        return new string(buffer, 0, length);
    }

    /// <summary>Never a part of the path, because that can hold a serial number or a Bluetooth address.</summary>
    internal static string BuildDisplayName(int index, string vid, string pid, string mi)
    {
        if (vid.Length == 0 || pid.Length == 0)
        {
            return $"Mouse #{index}  (unknown device)";
        }

        string name = $"Mouse #{index}  VID_{vid} PID_{pid}";
        return mi.Length > 0 ? $"{name} (MI_{mi})" : name;
    }

    internal static (string Vendor, string Product) Model(string path) => (MatchGroup(VidRegex(), path), MatchGroup(PidRegex(), path));

    private static string MatchGroup(Regex regex, string input)
    {
        Match match = regex.Match(input);
        return match.Success ? match.Groups[1].Value.ToUpperInvariant() : string.Empty;
    }

    // USB has "VID_046D&PID_C547". Bluetooth has "VID&02046D_PID&B35B" or "VID&0002046D_PID&B01A", with the registry of the number in front.
    [GeneratedRegex(@"VID(?:_|&(?:00)?0[12])([0-9A-F]{4})(?![0-9A-F])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VidRegex();

    [GeneratedRegex(@"PID[_&]([0-9A-F]{4})(?![0-9A-F])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PidRegex();

    [GeneratedRegex(@"MI_([0-9A-Fa-f]{2})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MiRegex();
}
