using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PulseLab.Windows.Devices;

public readonly record struct MouseRevision(string? Identity, string? Revision, string? BcdDevice,
    string? HidVersion, string? HidProduct)
{
    internal PulseLab.Windows.System.UsbPortInfo? Port { get; init; }
}

internal static partial class HidRevision
{
    // Metadata access only. No serial string, vendor commands, feature reports or read/write access.
    internal static MouseRevision Read(MouseDeviceInfo mouse, MouseRevision usb)
    {
        if (!mouse.RawPath.StartsWith(@"\\?\HID#", StringComparison.OrdinalIgnoreCase)) return usb;
        using var handle = CreateFileW(mouse.RawPath, 0, 3, 0, 3, 0, 0);
        var attributes = new Attributes { Size = (uint)Marshal.SizeOf<Attributes>() };
        if (handle.IsInvalid || !HidD_GetAttributes(handle, ref attributes) ||
            attributes.Vendor.ToString("X4") != mouse.VendorId || attributes.Product.ToString("X4") != mouse.ProductId)
            return usb;
        char[] buffer = new char[256];
        string? product = null;
        if (HidD_GetProductString(handle, buffer, buffer.Length * 2))
        {
            string text = new string(buffer.TakeWhile(c => c != 0 && !char.IsControl(c)).Take(128).ToArray()).Trim();
            if (text.Length > 0) product = text;
        }
        return usb with { HidVersion = attributes.Version.ToString("X4"), HidProduct = product };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Attributes { public uint Size; public ushort Vendor, Product, Version; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint mode, uint flags, nint template);

    [DllImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetAttributes(SafeFileHandle handle, ref Attributes attributes);

    [DllImport("hid.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetProductString(SafeFileHandle handle, [Out] char[] buffer, int length);
}
