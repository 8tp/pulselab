using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using PulseLab.Core;
using PulseLab.Windows.System;
using static PulseLab.Windows.Interop.NativeMethods;

namespace PulseLab.Windows.Reaction;

public sealed record ReactionMonitor(ReactionDisplay Display, int Left, int Top)
{
    public override string ToString() => $"{Display.Name}, {Display.Width} × {Display.Height}, {Display.Hertz:0.###} Hz, {Display.Source}";
}

/// <summary>A finished session, or the text key of the reason why there is none.</summary>
public sealed record ReactionOutcome(ReactionSession? Session, string Reason);

/// <summary>One native input pump and one D3D owner. Present and text layout never block WM_INPUT.</summary>
public sealed class ReactionWindow
{
    public delegate byte[] TextFrame(int width, int height, string title, string detail);
    private const string ClassName = "PulseLab.Reaction";
    private const uint Finished = 0x8001;
    private const string Stopped = "reaction.abort", FocusLost = "reaction.focus", NoDisplay = "reaction.missing";
    private readonly ConcurrentQueue<(long Time, bool Down)> _edges = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly TaskCompletionSource<ReactionOutcome> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ReactionSettings _settings;
    private readonly ReactionMonitor _monitor;
    private readonly TextFrame _frame;
    private volatile bool _cancelled;
    private volatile string _reason = Stopped;
    private nint _window;
    private bool _active, _pressed;
    private volatile bool _displayChanged;
    private Exception? _failure;
    private ReactionSession? _session;

    private ReactionWindow(ReactionMonitor monitor, ReactionSettings settings, TextFrame frame)
        => (_monitor, _settings, _frame) = (monitor, settings, frame);

    public static IReadOnlyList<ReactionMonitor> Monitors()
    {
        var previous = SetThreadDpiAwarenessContext(-4);
        try
        {
            var paths = DisplayProbe.Read().Paths;
            var monitors = new List<ReactionMonitor>();
            EnumDisplayMonitors(0, 0, (handle, _, _, _) =>
            {
                var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
                if (!GetMonitorInfoW(handle, ref info)) return true;
                var matches = paths.Where(p => info.Device.Equals(p.Source, StringComparison.OrdinalIgnoreCase)).ToList();
                string name = matches.Count == 0 ? info.Device : string.Join(" + ", matches.Select(p => p.Monitor));
                monitors.Add(new(new(name, info.Device, info.Right - info.Left, info.Bottom - info.Top,
                    matches.FirstOrDefault()?.Hertz), info.Left, info.Top));
                return true;
            }, 0);
            return monitors.OrderByDescending(m => m.Left == 0 && m.Top == 0).ToList();
        }
        finally { SetThreadDpiAwarenessContext(previous); }
    }

    public static Task<ReactionOutcome> RunAsync(ReactionMonitor monitor, ReactionSettings settings, TextFrame frame,
        CancellationToken cancellation = default)
    {
        settings.Validate();
        var test = new ReactionWindow(monitor, settings, frame);
        new Thread(() => test.Pump(cancellation)) { Name = "Reaction input", Priority = ThreadPriority.Highest }.Start();
        return test._done.Task;
    }

    private void Cancel()
    {
        _cancelled = true;
        _wake.Set();
    }

    private void Pump(CancellationToken cancellation)
    {
        WndProc procedure = OnMessage;
        var wc = new WNDCLASSEXW
        {
            CbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(), LpszClassName = ClassName,
            HInstance = GetModuleHandleW(null), LpfnWndProc = Marshal.GetFunctionPointerForDelegate(procedure),
        };
        bool registered = false, raw = false, hidden = false, clipped = false;
        RAWINPUTDEVICE[] earlier = [];
        var oldDpi = SetThreadDpiAwarenessContext(-4);
        var execution = SetThreadExecutionState(0x80000003);
        bool timer = timeBeginPeriod(1) == 0;
        var registration = cancellation.Register(Cancel);
        try
        {
            if (!Monitors().Contains(_monitor)) throw new InvalidOperationException("Display changed.");
            registered = RegisterClassExW(ref wc) != 0;
            if (!registered) throw new Win32Exception();
            var d = _monitor.Display;
            _window = CreateWindowExW(0, ClassName, "PulseLab Reaction", 0x80000000, _monitor.Left, _monitor.Top,
                d.Width, d.Height, 0, 0, wc.HInstance, 0);
            if (_window == 0) throw new Win32Exception();
            earlier = Registered();
            raw = Register(RIDEV_INPUTSINK, _window);
            if (!raw) throw new Win32Exception();
            ShowWindow(_window, 5);
            SetForegroundWindow(_window);
            if (GetForegroundWindow() != _window) throw new InvalidOperationException("Focus unavailable.");
            // Ignore auto-repeat when Space was already held as the window opened.
            _pressed = _settings.Input == ReactionInput.Space && GetAsyncKeyState(32) < 0;
            _active = true;
            ShowCursor(false);
            hidden = true;
            clipped = CursorConfiner.ConfineToMonitor(_window);

            var renderer = new Thread(Render) { Name = "Reaction D3D11", Priority = ThreadPriority.Highest };
            renderer.SetApartmentState(ApartmentState.STA);
            renderer.Start();
            while (GetMessageW(out var message, 0, 0, 0) > 0)
            {
                if (message.Hwnd == _window && message.Message == Finished) break;
                DispatchMessageW(ref message);
            }
            Cancel();
            renderer.Join();
        }
        catch (Exception ex) { _failure = ex; }
        finally
        {
            _active = false;
            if (raw)
            {
                // Windows keeps one registration per device type for the whole process.
                // Hand it back, or the Buttons and Timing pages stop receiving the mouse.
                Register(RIDEV_REMOVE, 0);
                if (earlier.Length > 0) RegisterRawInputDevices(earlier, (uint)earlier.Length, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
            }
            if (clipped) CursorConfiner.Release();
            if (hidden) ShowCursor(true);
            if (_window != 0) DestroyWindow(_window);
            if (registered) UnregisterClassW(ClassName, wc.HInstance);
            GC.KeepAlive(procedure);
            if (timer) timeEndPeriod(1);
            if (execution != 0) SetThreadExecutionState(execution);
            SetThreadDpiAwarenessContext(oldDpi);
            registration.Dispose();
            _wake.Dispose();
            if (_failure != null) _done.TrySetException(_failure);
            else _done.TrySetResult(new(_session, _reason));
        }
    }

    private static bool Register(uint flags, nint window) => RegisterRawInputDevices([
        new() { UsagePage = 1, Usage = 2, Flags = flags, Target = window },
        new() { UsagePage = 1, Usage = 6, Flags = flags, Target = window },
    ], 2, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());

    private static RAWINPUTDEVICE[] Registered()
    {
        uint count = 0, size = (uint)Marshal.SizeOf<RAWINPUTDEVICE>();
        GetRegisteredRawInputDevices(null, ref count, size);
        if (count == 0) return [];
        var devices = new RAWINPUTDEVICE[count];
        uint read = GetRegisteredRawInputDevices(devices, ref count, size);
        return read == uint.MaxValue ? [] : [.. devices.Take((int)read).Where(d => d.UsagePage == 1 && d.Usage is 2 or 6)];
    }

    private nint OnMessage(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        long now = Stopwatch.GetTimestamp(); // QPC on Windows, before decoding or checking focus.
        switch (msg)
        {
            case WM_INPUT when _active && GetForegroundWindow() == hwnd:
                ReadInput(lParam, now);
                break;
            case 0x0020: return 1; // WM_SETCURSOR
            case 0x0112 when (wParam & 0xfff0) is 0xf140 or 0xf170: return 0; // screensaver / monitor power
            case 0x0100 when wParam == 27:
            case WM_CLOSE:
                Cancel();
                return 0;
            case 0x007e when _active: // Exclusive transitions can also send WM_DISPLAYCHANGE.
                _displayChanged = true;
                _wake.Set();
                break;
            case 0x0008 when _active: // WM_KILLFOCUS
            case 0x0006 when _active && (wParam & 0xffff) == 0:
                if (!_cancelled) _reason = FocusLost;
                Cancel();
                break;
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private unsafe void ReadInput(nint handle, long ticks)
    {
        byte* data = stackalloc byte[64];
        uint size = 64, header = (uint)(8 + 2 * IntPtr.Size);
        uint count = GetRawInputData(handle, RID_INPUT, (nint)data, ref size, header);
        if (count == uint.MaxValue || count < header + 8) return;
        byte* report = data + header;
        if (*(uint*)data == 1)
        {
            ushort key = *(ushort*)(report + 6);
            bool down = (*(ushort*)(report + 2) & 1) == 0;
            if (key == 27 && down) Cancel();
            if (key == 32 && _settings.Input == ReactionInput.Space) Edge(ticks, down);
        }
        else if (*(uint*)data == RIM_TYPEMOUSE && _settings.Input != ReactionInput.Space)
        {
            int flags = *(ushort*)(report + 4);
            int mask = 1 << (2 * (int)_settings.Input);
            if ((flags & mask) != 0) Edge(ticks, true);
            if ((flags & (mask << 1)) != 0) Edge(ticks, false);
        }
    }

    private void Edge(long ticks, bool down)
    {
        if (down == _pressed) return;
        _pressed = down;
        _edges.Enqueue((ticks, down));
        _wake.Set();
    }

    private void Render()
    {
        var previous = SetThreadDpiAwarenessContext(-4);
        try
        {
            using var chain = new ReactionSwapChain(_window, _monitor.Display);
            _session = RunTrials(chain);
        }
        catch (Exception ex) { if (!_cancelled) _failure = ex; }
        finally
        {
            SetThreadDpiAwarenessContext(previous);
            PostMessageW(_window, Finished, 0, 0);
        }
    }

    private ReactionSession? RunTrials(ReactionSwapChain chain)
    {
        long frequency = Stopwatch.Frequency;
        var test = new ReactionTest(_settings, frequency);
        var display = _monitor.Display;
        var start = DateTimeOffset.UtcNow;
        string input = Loc.T("reaction." + _settings.Input);
        string hint = Loc.T("reaction.begin", input);
        long Show(string title, string detail) => chain.Message(_frame(display.Width, display.Height, title, detail));
        long deadline = 0;
        long prompt = Show(Loc.T("reaction.ready"), hint);
        while (!_cancelled)
        {
            if (chain.Hidden || GetForegroundWindow() != _window)
            {
                _reason = FocusLost;
                break;
            }
            if (_displayChanged)
            {
                _displayChanged = false;
                if (!Monitors().Contains(_monitor))
                {
                    _reason = NoDisplay;
                    break;
                }
            }
            var before = test.Phase;
            if (_edges.TryDequeue(out var edge))
            {
                // Do not let a queued double-click acknowledge a prompt that wasn't shown yet.
                if (edge.Time >= prompt || !edge.Down) test.Input(_settings.Input, edge.Down, edge.Time);
            }
            else if (deadline == 0 || Stopwatch.GetTimestamp() < deadline)
            {
                int timeout = deadline == 0 ? Timeout.Infinite :
                    Math.Max(1, (int)Math.Ceiling((deadline - Stopwatch.GetTimestamp()) * 1000d / frequency));
                _wake.WaitOne(timeout);
                continue;
            }
            else if (before == ReactionPhase.Waiting)
            {
                long presented = chain.Solid(_settings.Stimulus);
                test.Stimulus(presented, chain.TryRefresh(presented));
                deadline = test.Latest;
            }
            else if (before == ReactionPhase.Stimulus) test.Miss();
            else test.EndFeedback();

            if (before == test.Phase) continue;
            switch (test.Phase)
            {
                case ReactionPhase.Waiting:
                    double delay = (_settings.MinSeconds + Random.Shared.NextDouble() *
                        (_settings.MaxSeconds - _settings.MinSeconds)) * 1000;
                    long background = chain.Solid(_settings.Background);
                    test.Background(background, delay);
                    deadline = background + (long)(delay * frequency / 1000);
                    break;
                case ReactionPhase.TooSoon or ReactionPhase.Missed:
                    prompt = Show(Loc.T(test.Phase == ReactionPhase.Missed ? "reaction.missed" : "reaction.early"), hint);
                    deadline = 0;
                    break;
                case ReactionPhase.Feedback:
                    var ms = test.Trials[^1].ResponseMs(frequency, ReactionTrial.ClockOf(test.Trials));
                    long shown = Show(ms.ToString("F1", Loc.CurrentCulture) + " ms", $"{test.Trials.Count} / {_settings.Trials}");
                    deadline = shown + frequency * 9 / 10;
                    break;
                case ReactionPhase.Complete:
                    return new(start, _settings, display, ReactionSwapChain.Renderer,
                        chain.Exclusive ? "Exclusive" : "Borderless", RuntimeInformation.OSDescription, frequency, [.. test.Trials]);
            }
        }
        test.Abort();
        return null;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public uint Size;
        public int Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom, Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }
    private delegate bool MonitorCallback(nint monitor, nint dc, nint bounds, nint data);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorCallback callback, nint data);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfoW(nint handle, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern int ShowCursor(bool show);
    [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint state);
    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint period);
    [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint period);
}
