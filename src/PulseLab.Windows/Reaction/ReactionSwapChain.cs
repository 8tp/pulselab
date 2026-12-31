using System.Diagnostics;
using System.Runtime.InteropServices;
using PulseLab.Core;

namespace PulseLab.Windows.Reaction;

/// <summary>Render-thread-only DXGI/D3D11 ownership. COM slots include the inherited IUnknown methods.</summary>
internal sealed unsafe class ReactionSwapChain : IDisposable
{
    private const uint Bgra8Unorm = 87, FlipDiscard = 4, RenderTargetOutput = 0x20;
    private const int NotFound = unchecked((int)0x887A0002), Occluded = 0x087A0001;
    private nint _factory, _adapter, _output, _device, _context, _chain, _buffer, _view;
    private readonly ReactionDisplay _display;
    public bool Exclusive { get; private set; }

    /// <summary>Windows did not show a frame, because something else covered the screen.</summary>
    public bool Hidden { get; private set; }
    public const string Renderer = "D3D11 / BGRA8_UNORM / FLIP_DISCARD / 2 buffers / latency 1 / sync 1";

    [StructLayout(LayoutKind.Sequential)]
    private struct ChainDesc
    {
        public uint Width, Height, Numerator, Denominator, Format, Scanline, Scaling;
        public uint Samples, Quality, Usage, Count;
        public nint Window;
        public int Windowed;
        public uint Effect, Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OutputDesc
    {
        public fixed char Name[32];
        public int Left, Top, Right, Bottom, Attached, Rotation;
        public nint Monitor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FrameStats
    {
        public uint PresentCount, PresentRefreshCount, SyncRefreshCount;
        public long SyncQpcTime, SyncGpuTime;
    }

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(in Guid iid, out nint factory);

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(nint adapter, uint driverType, nint software, uint flags,
        nint levels, uint count, uint sdk, out nint device, out uint featureLevel, out nint context);

    private static nint Slot(nint obj, int index) => (*(nint**)obj)[index];
    private static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);

    public ReactionSwapChain(nint hwnd, ReactionDisplay display)
    {
        _display = display;
        try
        {
            Check(CreateDXGIFactory1(new Guid("770aae78-f26f-4dba-a829-253c83d1b387"), out _factory));
            FindOutput();
            Check(D3D11CreateDevice(_adapter, 0, 0, 0x20, 0, 0, 7, out _device, out _, out _context));
            // A waitable swap chain cannot enter D3D11 exclusive mode. Limit this dedicated device instead.
            Guid device1 = new("77db970f-6276-48ba-ba28-070143b4392c");
            Check(Marshal.QueryInterface(_device, in device1, out nint dxgi));
            try { Check(((delegate* unmanaged[Stdcall]<nint, uint, int>)Slot(dxgi, 12))(dxgi, 1)); }
            finally { Marshal.Release(dxgi); }

            ChainDesc desc = new()
            {
                Width = (uint)display.Width, Height = (uint)display.Height, Format = Bgra8Unorm, Samples = 1,
                Usage = RenderTargetOutput, Count = 2, Window = hwnd, Windowed = 1, Effect = FlipDiscard,
            };
            nint chain = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, nint, ChainDesc*, nint*, int>)Slot(_factory, 10))
                (_factory, _device, &desc, &chain));
            _chain = chain;
            Check(((delegate* unmanaged[Stdcall]<nint, nint, uint, int>)Slot(_factory, 8))(_factory, hwnd, 3));
            if (SetExclusive(true) == 0)
            {
                Exclusive = true;
                if (Resize() < 0)
                {
                    Check(SetExclusive(false));
                    Exclusive = false;
                    Check(Resize());
                }
            }
            Guid texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
            nint buffer = 0, view = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, uint, Guid*, nint*, int>)Slot(_chain, 9))
                (_chain, 0, &texture2D, &buffer));
            _buffer = buffer;
            Check(((delegate* unmanaged[Stdcall]<nint, nint, nint, nint*, int>)Slot(_device, 9))
                (_device, _buffer, 0, &view));
            _view = view;
        }
        catch { Dispose(); throw; }
    }

    private void FindOutput()
    {
        for (uint i = 0; ; i++)
        {
            nint adapter = 0;
            int hr = ((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(_factory, 12))(_factory, i, &adapter);
            if (hr == NotFound) throw new InvalidOperationException("Display disconnected.");
            Check(hr);
            _adapter = adapter;
            for (uint j = 0; ; j++)
            {
                nint output = 0;
                hr = ((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(adapter, 7))(adapter, j, &output);
                if (hr == NotFound) break;
                Check(hr);
                _output = output;
                OutputDesc desc;
                Check(((delegate* unmanaged[Stdcall]<nint, OutputDesc*, int>)Slot(output, 7))(output, &desc));
                if (desc.Attached != 0 && _display.Source.Equals(new string(desc.Name), StringComparison.OrdinalIgnoreCase) &&
                    _display.Width == desc.Right - desc.Left && _display.Height == desc.Bottom - desc.Top) return;
                Release(ref _output);
            }
            Release(ref _adapter);
        }
    }

    private int SetExclusive(bool enabled) =>
        ((delegate* unmanaged[Stdcall]<nint, int, nint, int>)Slot(_chain, 10))(_chain, enabled ? 1 : 0, enabled ? _output : 0);

    private int Resize() =>
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, uint, uint, uint, int>)Slot(_chain, 13))
            (_chain, 2, (uint)_display.Width, (uint)_display.Height, Bgra8Unorm, 0);

    public long Solid(string hex)
    {
        var rgb = Convert.FromHexString(hex.AsSpan(1));
        float* color = stackalloc float[4] { rgb[0] / 255f, rgb[1] / 255f, rgb[2] / 255f, 1 };
        ((delegate* unmanaged[Stdcall]<nint, nint, float*, void>)Slot(_context, 50))(_context, _view, color);
        return Present();
    }

    public long Message(byte[] pixels)
    {
        if (pixels.Length != checked(_display.Width * _display.Height * 4)) throw new ArgumentException(nameof(pixels));
        fixed (byte* data = pixels)
            ((delegate* unmanaged[Stdcall]<nint, nint, uint, nint, byte*, uint, uint, void>)Slot(_context, 48))
                (_context, _buffer, 0, 0, data, (uint)_display.Width * 4, 0);
        return Present();
    }

    private long Present()
    {
        int hr = ((delegate* unmanaged[Stdcall]<nint, uint, uint, int>)Slot(_chain, 8))(_chain, 1, 0);
        long ticks = Stopwatch.GetTimestamp();
        Check(hr);
        Hidden |= hr == Occluded; // Other success codes still showed the frame.
        return ticks;
    }

    // Never project a sample across refreshes (VRR). Require the exact present and vblank.
    public long? TryRefresh(long returned)
    {
        uint id;
        if (((delegate* unmanaged[Stdcall]<nint, uint*, int>)Slot(_chain, 17))(_chain, &id) != 0 || id == 0) return null;
        long tolerance = (long)(Stopwatch.Frequency * Math.Clamp(2.0 / (_display.Hertz ?? 60), .008, .08));
        do
        {
            FrameStats stats;
            if (((delegate* unmanaged[Stdcall]<nint, FrameStats*, int>)Slot(_chain, 16))(_chain, &stats) == 0 &&
                stats.PresentCount == id && stats.PresentRefreshCount == stats.SyncRefreshCount &&
                stats.SyncQpcTime >= returned - tolerance && stats.SyncQpcTime <= Stopwatch.GetTimestamp())
                return stats.SyncQpcTime;
            Thread.Sleep(1);
        } while (Stopwatch.GetTimestamp() - returned < tolerance);
        return null;
    }

    private static void Release(ref nint obj)
    {
        if (obj != 0) Marshal.Release(obj);
        obj = 0;
    }

    public void Dispose()
    {
        Release(ref _view);
        Release(ref _buffer);
        if (_chain != 0) SetExclusive(false);
        Release(ref _chain);
        Release(ref _context);
        Release(ref _device);
        Release(ref _output);
        Release(ref _adapter);
        Release(ref _factory);
    }
}
