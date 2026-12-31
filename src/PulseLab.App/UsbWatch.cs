using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using PulseLab.Windows.Devices;

namespace PulseLab.App;

/// <summary>While a page is open: the USB devices of this PC and the mouse in use.</summary>
internal sealed class UsbWatch
{
    private const int WM_DEVICECHANGE = 0x0219, DBT_DEVNODES_CHANGED = 7;

    private readonly DispatcherTimer _settle = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly DispatcherTimer _listen = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly MovingMouse _moving = new();
    private HwndSource? _source;
    private ListedMouse? _moved;
    private nint _unlisted;
    private bool _reading, _readAgain;

    public UsbWatch()
    {
        _settle.Tick += (_, _) => { _settle.Stop(); Refresh(); };
        _listen.Tick += (_, _) => { if (_source != null) _moving.Listen(_source.Handle); };
    }

    /// <summary>Null until it was read for the first time.</summary>
    public UsbNow? Now { get; private set; }

    /// <summary>The mouse that was moved last. With only one mouse there is no need to move it.</summary>
    public ListedMouse? Mouse => _moved ?? Now?.Only;

    /// <summary><see cref="Now"/> was read again, or another mouse was moved.</summary>
    public event Action? Changed;

    /// <summary>Comes about four times a second while a mouse is being moved.</summary>
    public event Action<ListedMouse>? Moving;

    /// <param name="listen">Also finds the mouse in use. Windows sends mouse reports to one window per program, so this has to wait while a capture runs.</param>
    public void Start(Visual page, bool listen = true)
    {
        if (_source == null && PresentationSource.FromVisual(page) is HwndSource source)
        {
            _source = source;
            source.AddHook(OnMessage);
            Refresh();
        }

        if (!listen || _source == null)
        {
            StopListening();
            return;
        }

        _moving.Listen(_source.Handle);
        _listen.Start();
    }

    public void StopListening()
    {
        _listen.Stop();
        _moving.Stop();
    }

    public void Stop()
    {
        _settle.Stop();
        StopListening();
        _source?.RemoveHook(OnMessage);
        _source = null;
    }

    public async void Refresh()
    {
        _readAgain = _reading;
        if (_reading) return;
        _reading = true;
        try
        {
            do
            {
                _readAgain = false;
                try
                {
                    Now = await Task.Run(UsbNow.Read);
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or DllNotFoundException or EntryPointNotFoundException)
                {
                    AppLog.Write("USB chain", ex);
                }

                if (_moved != null) _moved = Now?.Find(_moved);
                Changed?.Invoke();
            }
            while (_readAgain);
        }
        finally
        {
            _reading = false;
        }
    }

    /// <summary>A report came from the mouse with this Raw Input handle.</summary>
    public void Follow(nint handle)
    {
        if (Now == null) return;
        if (Now.Mice.FirstOrDefault(m => m.Device.Handle == handle) is not { } mouse)
        {
            // Plugged in a moment ago. Look once, because an unlisted device stays unlisted.
            if (_unlisted != handle && !_reading) Refresh();
            _unlisted = handle;
            return;
        }

        bool same = Mouse?.SameDevice(mouse) == true;
        _moved = mouse;
        if (!same) Changed?.Invoke();
        Moving?.Invoke(mouse);
    }

    internal void ShowPreview(UsbNow now, ListedMouse mouse)
    {
        (Now, _moved) = (now, mouse);
        Changed?.Invoke();
    }

    private nint OnMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == WM_DEVICECHANGE && wParam == DBT_DEVNODES_CHANGED)
        {
            // One device causes several of these. Wait for the last.
            _settle.Stop();
            _settle.Start();
        }
        else if (message == MovingMouse.WM_INPUT && _moving.Read(lParam) is var device and not 0)
        {
            Follow(device);
        }

        return 0;
    }
}
