using static System.Buffers.Binary.BinaryPrimitives;

namespace PulseLab.Windows.System;

// A PCI controller and its downstream port chain identify a physical USB attachment,
// not a HID collection. Never export kernel pointers, device paths or report bytes.
internal sealed record UsbRoute(uint Bus, uint Device, uint Function, ushort Vendor, ushort Product, int[] Ports)
{
    public bool SameAttachment(UsbRoute? other) => other != null &&
        (Bus, Device, Function, Vendor, Product) == (other.Bus, other.Device, other.Function, other.Vendor, other.Product)
        && Ports.SequenceEqual(other.Ports);

    public bool MatchesPorts(ReadOnlySpan<byte> data)
    {
        if (Ports.Length is < 1 or > 6 || data.Length < 28 || ReadUInt32LittleEndian(data) != Ports.Length) return false;
        for (int i = 0; i < Ports.Length; i++)
            if (ReadUInt32LittleEndian(data[(4 + 4 * i)..]) != Ports[i]) return false;
        return true;
    }
}

/// <summary>Fixed layout metadata from the UCX and USBPORT provider manifests.</summary>
internal sealed class UsbRouteMatcher(UsbRoute route)
{
    private readonly HashSet<ulong> _controllers = [];
    private readonly HashSet<(ulong Controller, ulong Device)> _devices = [];
    private readonly HashSet<(ulong Device, ulong Pipe)> _pipes = [];
    private bool _changed;
    private bool _legacySeen;

    public bool Available => !_changed && (_legacySeen ||
        _devices.Any(d => _controllers.Contains(d.Controller) && _pipes.Any(p => p.Device == d.Device)));

    private static ulong Ptr(ReadOnlySpan<byte> data, int width, int index) =>
        width == 8 ? ReadUInt64LittleEndian(data[(index * width)..]) : ReadUInt32LittleEndian(data[(index * width)..]);

    private static bool InterruptIn(ReadOnlySpan<byte> descriptor) =>
        descriptor.Length >= 7 && descriptor[0] == 7 && descriptor[1] == 5 &&
        (descriptor[2] & 0x8f) > 0x80 && (descriptor[3] & 3) == 3;

    public void Observe(ushort id, byte version, byte opcode, int width, ReadOnlySpan<byte> data)
    {
        if (width is not (4 or 8) || opcode != 12 || version != 0) return;
        // Invalidate on any UCX topology change. A reused pointer could now describe a different device.
        if (id is 8 or 9 or 14 or 15 or 16 or 17) { _changed = true; return; }
        if (id == 3 && data.Length >= width + 28 && ReadUInt32LittleEndian(data[(width + 4)..]) == route.Bus &&
            ReadUInt32LittleEndian(data[(width + 8)..]) == route.Device && ReadUInt32LittleEndian(data[(width + 12)..]) == route.Function)
            _controllers.Add(Ptr(data, width, 0));
        if (id == 5 && data.Length >= 3 * width + 32 && route.MatchesPorts(data[(3 * width + 4)..]))
            _devices.Add((Ptr(data, width, 0), Ptr(data, width, 2)));
        if (id == 6 && data.Length >= 3 * width + 7 && InterruptIn(data[(3 * width)..]))
            _pipes.Add((Ptr(data, width, 0), Ptr(data, width, 2)));
    }

    public bool Matches(bool ucx, int width, ReadOnlySpan<byte> data)
    {
        if (_changed || width is not (4 or 8)) return false;
        if (ucx)
        {
            if (data.Length < 5 * width) return false;
            ulong controller = Ptr(data, width, 0), device = Ptr(data, width, 1), pipe = Ptr(data, width, 2);
            return controller != 0 && device != 0 && pipe != 0 && _controllers.Contains(controller) &&
                _devices.Contains((controller, device)) && _pipes.Contains((device, pipe));
        }

        // USBPORT_HC, USBPORT_Device, USBPORT_Endpoint, then the seven-byte endpoint descriptor.
        int model = 2 * width + 12;
        int endpoint = model + 40 + 3 * width;
        if (data.Length < endpoint + 7 || ReadUInt32LittleEndian(data[width..]) != route.Bus ||
            ReadUInt16LittleEndian(data[(width + 4)..]) != route.Device ||
            ReadUInt16LittleEndian(data[(width + 6)..]) != route.Function ||
            ReadUInt16LittleEndian(data[model..]) != route.Vendor ||
            ReadUInt16LittleEndian(data[(model + 2)..]) != route.Product ||
            !route.MatchesPorts(data[(model + 4)..]) || !InterruptIn(data[endpoint..])) return false;
        _legacySeen = true;
        return true;
    }
}
