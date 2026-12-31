using System.Runtime.InteropServices;
using PulseLab.Windows.Interop;

namespace PulseLab.Windows.Devices;

/// <summary>
/// Finds out which mouse is being moved. It listens for one Raw Input report and then stops, because an
/// 8,000 Hz mouse would otherwise keep the window busy.
/// </summary>
public sealed class MovingMouse
{
    public const int WM_INPUT = 0x00FF;
    private nint _window;

    /// <summary>Asks for the next report to be sent to <paramref name="window"/>.</summary>
    public void Listen(nint window)
    {
        // One window per process can receive a device class. Leave it alone if a measurement has it.
        if (_window == 0 && Registered() == 0 && Register(0, window)) _window = window;
    }

    public void Stop()
    {
        // A measurement may have taken over in the meantime.
        if (_window != 0 && Registered() == _window) Register(NativeMethods.RIDEV_REMOVE, 0);
        _window = 0;
    }

    /// <summary>The device handle from a WM_INPUT message, or 0. Stops listening once it has one.</summary>
    public unsafe nint Read(nint input)
    {
        if (_window == 0) return 0;
        byte* data = stackalloc byte[NativeMethods.MouseRawInputSize];
        uint size = NativeMethods.MouseRawInputSize;
        uint read = NativeMethods.GetRawInputData(input, NativeMethods.RID_INPUT, (nint)data, ref size, NativeMethods.RawInputHeaderSize);
        nint device = read is uint.MaxValue or 0 ? 0 : *(nint*)(data + 8); // RAWINPUTHEADER.hDevice
        if (device != 0) Stop();
        return device;
    }

    /// <summary>The window that gets this program's mouse reports, or 0.</summary>
    private static nint Registered()
    {
        uint count = 8;
        var devices = new NativeMethods.RAWINPUTDEVICE[count];
        uint read = NativeMethods.GetRegisteredRawInputDevices(devices, ref count, (uint)Marshal.SizeOf<NativeMethods.RAWINPUTDEVICE>());
        return read == uint.MaxValue ? 0 : devices.Take((int)read).FirstOrDefault(d => d is { UsagePage: 1, Usage: 2 }).Target;
    }

    private static bool Register(uint flags, nint window) => NativeMethods.RegisterRawInputDevices(
        [new() { UsagePage = 1, Usage = 2, Flags = flags, Target = window }], 1, (uint)Marshal.SizeOf<NativeMethods.RAWINPUTDEVICE>());
}
