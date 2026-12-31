using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using PulseLab.Core;
using PulseLab.Windows.Devices;
using PulseLab.Windows.Interop;

namespace PulseLab.Windows.Capture;

/// <summary>Snapshot returned when a recording stops.</summary>
public sealed record CaptureResult(
    IReadOnlyList<InputEvent> Events,
    long QpcFrequency,
    long DurationTicks,
    int QueueErrors,
    int DamagedReports,
    int OverflowCount,
    IReadOnlyList<MouseDeviceInfo> Devices)
{
    /// <summary>Reports with a position on the screen instead of a movement, as remote desktops, virtual machines and tablets send them. They count as not moved.</summary>
    public int AbsoluteReports { get; init; }

    /// <summary>Messages about a report whose data Windows no longer had. For the log, to find out whether this happens at all.</summary>
    public int UnreadMessages { get; init; }

    /// <summary>Mice that were unplugged since the session started. What is missing after that says nothing about them.</summary>
    public IReadOnlyCollection<int> Unplugged { get; init; } = [];
}

/// <summary>
/// Records mouse reports (Raw Input) on a thread of its own, which has a window that nobody sees.
///
/// When a WM_INPUT message arrives, the clock is read before anything else. The report of that message gets this
/// time for itself (<see cref="StampKind.Own"/>). If more reports are waiting by then, they are read in one go and get
/// one time together (<see cref="StampKind.Shared"/>). The analysis leaves those out of the timing and counts them as buffered.
/// </summary>
/// <param name="forRun">
/// The windows of this program get no pointer messages while the session exists, so they cannot be used with the mouse.
/// Handling one takes a lock that Windows also needs to hand over the next report. In our tests at 8,000 Hz, late
/// reports were about 40 % rarer without them.
/// </param>
public sealed class MouseCaptureSession(bool forRun = false) : IDisposable
{
    private const int MaxEvents = 2_000_000;
    private const int RunCapacity = 100_000; // 10 s at 8 kHz plus headroom
    private const long MiB = 1024 * 1024;
    private const int QueueBufferBytes = 1 << 16;
    private const int MaxQueueReads = 16;
    private const int TriggerBufferBytes = 128;
    private const string WindowClassName = "PulseLab.RawInputCapture";

    private static readonly ConcurrentDictionary<nint, MouseCaptureSession> s_windows = new();
    private static readonly NativeMethods.WndProc s_wndProc = StaticWndProc;

    private readonly object _gate = new();
    private readonly List<InputEvent> _events = new(8192);
    // Every accepted entry takes at least MouseRawInputSize bytes in the native queue buffer.
    private readonly RawMouseReport[] _batch = new RawMouseReport[QueueBufferBytes / NativeMethods.MouseRawInputSize];
    private readonly Dictionary<nint, int> _deviceIds = new();
    private readonly ManualResetEventSlim _started = new(false);

    private Thread? _thread;
    private Exception? _startError;
    private nint _hwnd;
    private bool _registered;
    private bool _classRegistered;
    private IReadOnlyList<MouseDeviceInfo> _devices = [];

    private nint _triggerBuffer;
    private nint _queueBuffer;

    private volatile bool _recording;
    private int _deviceFilter = -1;
    private long _recordStartTicks;
    private long _recordEndTicks;
    private int _nextBatch;
    private int _overflowCount;
    private int _queueErrors;
    private int _damagedReports, _absolute, _unread;
    private readonly HashSet<int> _unplugged = []; // under _gate
    private int _nextDevice;
    private volatile bool _disposed;
    private Action<InputEvent>? _liveSink;
    private GCLatencyMode _savedLatencyMode;
    private bool _latencyModeChanged;
    private bool _prepared;

    public IReadOnlyList<MouseDeviceInfo> Devices => _devices;

    /// <summary>True while the best-effort no-GC region is active for the current recording.</summary>
    public bool NoGcRegionActive => NoGcBudgetBytes != 0 && GCSettings.LatencyMode == GCLatencyMode.NoGCRegion;

    /// <summary>Budget granted at preparation, even if a forced collection later ends the region.</summary>
    public long NoGcBudgetBytes { get; private set; }

    internal long RecordingOrigin => _recordStartTicks;

    public (int QueueErrors, int DamagedReports) ReadErrors
    {
        get { lock (_gate) return (_queueErrors, _damagedReports); }
    }

    /// <summary>
    /// Optional callback for live tools (button tester). Invoked on the capture thread for every
    /// accepted report, whether or not a recording is running. Keep it short and marshal to the UI yourself.
    /// </summary>
    public void SetLiveSink(Action<InputEvent>? sink) => Volatile.Write(ref _liveSink, sink);

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_thread != null)
        {
            throw new InvalidOperationException("Capture thread already started.");
        }

        _thread = new Thread(ThreadMain)
        {
            IsBackground = true,
            Name = "PulseLab.MouseCapture",
            Priority = ThreadPriority.AboveNormal,
        };
        _thread.Start();

        if (!_started.Wait(5000))
        {
            _disposed = true; // The thread ends by itself as soon as Windows lets it go on.
            CloseWindow();
            throw new TimeoutException("Recording did not start: Windows gave no answer for 5 seconds.");
        }

        if (_startError != null)
        {
            throw new InvalidOperationException("Could not start mouse capture: " + _startError.Message, _startError);
        }
    }

    /// <summary>
    /// Does the slow part of the garbage collection setup during the countdown, while the capture thread is still reading
    /// input. Call StartRecording at zero, or CancelRecording if the countdown is cancelled.
    /// </summary>
    /// <param name="longRun">Keeps room for minutes of reports instead of one ten-second run.</param>
    public void PrepareRecording(bool longRun = false)
    {
        lock (_gate)
        {
            PrepareRecordingLocked(shortRun: !longRun);
        }
    }

    private void PrepareRecordingLocked(bool shortRun)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_thread == null)
        {
            throw new InvalidOperationException("Call Start() before StartRecording().");
        }

        if (_recording)
        {
            throw new InvalidOperationException("A recording is already running.");
        }

        if (!_prepared)
        {
            if (shortRun)
            {
                _events.EnsureCapacity(RunCapacity);
            }

            // The app needs little more than its own pages once the room for reports is reserved.
            // A long recording from the command line can grow the list up to its limit.
            BeginGcHygiene(shortRun ? 128 * MiB : 1024 * MiB);
            _prepared = true;
        }
    }

    /// <summary>Starts collecting events. <paramref name="deviceIndex"/> of -1 accepts every mouse.</summary>
    public void StartRecording(int deviceIndex = -1)
    {
        lock (_gate)
        {
            PrepareRecordingLocked(shortRun: false);
            _events.Clear();
            _overflowCount = 0;
            _queueErrors = 0;
            _damagedReports = 0;
            _absolute = 0;
            _unread = 0;
            Volatile.Write(ref _deviceFilter, deviceIndex);
            _recordStartTicks = Stopwatch.GetTimestamp();
            _recordEndTicks = _recordStartTicks;
            _recording = true;
        }
    }

    private void BeginGcHygiene(long initialBudget)
    {
        try
        {
            _savedLatencyMode = GCSettings.LatencyMode;
            GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency;
            _latencyModeChanged = true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            _latencyModeChanged = false;
        }

        for (long budget = initialBudget; budget >= 32 * MiB; budget /= 2)
        {
            try
            {
                if (GC.TryStartNoGCRegion(budget))
                {
                    NoGcBudgetBytes = budget;
                    break;
                }
            }
            catch (Exception ex) when (ex is ArgumentOutOfRangeException or InvalidOperationException)
            {
                // Try the next smaller budget.
            }
        }
    }

    private void EndGcHygiene()
    {
        _prepared = false;
        if (NoGcBudgetBytes != 0)
        {
            NoGcBudgetBytes = 0;
            try
            {
                GC.EndNoGCRegion();
            }
            catch (InvalidOperationException)
            {
                // Already ended.
            }
        }

        if (_latencyModeChanged)
        {
            _latencyModeChanged = false;
            try
            {
                GCSettings.LatencyMode = _savedLatencyMode;
            }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
            {
                // Best effort.
            }
        }
    }

    public CaptureResult StopRecording()
    {
        lock (_gate)
        {
            if (!_recording)
            {
                throw new InvalidOperationException("No recording is running.");
            }

            _recording = false;
            _recordEndTicks = Stopwatch.GetTimestamp();
            EndGcHygiene();
            return new CaptureResult(
                _events.ToArray(),
                Stopwatch.Frequency,
                Math.Max(0, _recordEndTicks - _recordStartTicks),
                _queueErrors,
                _damagedReports,
                _overflowCount,
                _devices) { AbsoluteReports = _absolute, UnreadMessages = _unread, Unplugged = _unplugged.ToArray() };
        }
    }

    /// <summary>Ends the countdown or the recording and throws the reports away.</summary>
    public void CancelRecording()
    {
        lock (_gate)
        {
            _recording = false;
            EndGcHygiene();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelRecording();

        Thread? thread = _thread;
        if (thread != null && thread.IsAlive)
        {
            CloseWindow();
            if (!thread.Join(3000)) return; // It still needs the event below.
        }

        _started.Dispose();
    }

    private void CloseWindow()
    {
        Interlocked.MemoryBarrier(); // Either this sees the window, or the thread sees _disposed.
        nint hwnd = Volatile.Read(ref _hwnd);
        if (hwnd != 0) NativeMethods.PostMessageW(hwnd, NativeMethods.WM_CLOSE, 0, 0);
    }

    private void ThreadMain()
    {
        try
        {
            _devices = MouseDevices.Enumerate();
            _deviceIds.Clear();
            foreach (MouseDeviceInfo device in _devices)
            {
                _deviceIds[device.Handle] = device.Index;
            }

            _nextDevice = _devices.Count;

            unsafe
            {
                _triggerBuffer = (nint)NativeMemory.AllocZeroed(TriggerBufferBytes);
                _queueBuffer = (nint)NativeMemory.AlignedAlloc(QueueBufferBytes, 64);
            }

            nint instance = NativeMethods.GetModuleHandleW(null);
            var windowClass = new NativeMethods.WNDCLASSEXW
            {
                CbSize = (uint)Marshal.SizeOf<NativeMethods.WNDCLASSEXW>(),
                LpfnWndProc = Marshal.GetFunctionPointerForDelegate(s_wndProc),
                HInstance = instance,
                LpszClassName = WindowClassName,
            };

            if (NativeMethods.RegisterClassExW(ref windowClass) == 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "RegisterClassExW failed.");
            }

            _classRegistered = true;

            nint hwnd = NativeMethods.CreateWindowExW(
                0, WindowClassName, string.Empty, 0,
                0, 0, 0, 0,
                NativeMethods.HwndMessage, 0, instance, 0);
            if (hwnd == 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateWindowExW failed.");
            }

            Volatile.Write(ref _hwnd, hwnd);
            s_windows[hwnd] = this;
            Interlocked.MemoryBarrier();
            if (_disposed) throw new OperationCanceledException(); // Nobody waited for a slow start.

            var registration = new[]
            {
                new NativeMethods.RAWINPUTDEVICE
                {
                    UsagePage = NativeMethods.HID_USAGE_PAGE_GENERIC,
                    Usage = NativeMethods.HID_USAGE_GENERIC_MOUSE,
                    Flags = NativeMethods.MouseRegistrationFlags | (forRun ? NativeMethods.RIDEV_NOLEGACY : 0),
                    Target = hwnd,
                },
            };

            if (!NativeMethods.RegisterRawInputDevices(
                    registration,
                    1,
                    (uint)Marshal.SizeOf<NativeMethods.RAWINPUTDEVICE>()))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "RegisterRawInputDevices (mouse) failed.");
            }

            _registered = true;
        }
        catch (Exception ex)
        {
            _startError = ex;
            _started.Set();
            CleanupNative();
            return;
        }

        _started.Set();

        try
        {
            while (NativeMethods.GetMessageW(out NativeMethods.MSG msg, 0, 0, 0) > 0)
            {
                NativeMethods.TranslateMessage(ref msg);
                NativeMethods.DispatchMessageW(ref msg);
            }
        }
        finally
        {
            CleanupNative();
        }
    }

    private void CleanupNative()
    {
        try
        {
            if (_registered)
            {
                _registered = false;
                var removal = new[]
                {
                    new NativeMethods.RAWINPUTDEVICE
                    {
                        UsagePage = NativeMethods.HID_USAGE_PAGE_GENERIC,
                        Usage = NativeMethods.HID_USAGE_GENERIC_MOUSE,
                        Flags = NativeMethods.RIDEV_REMOVE,
                        Target = 0,
                    },
                };
                NativeMethods.RegisterRawInputDevices(
                    removal, 1, (uint)Marshal.SizeOf<NativeMethods.RAWINPUTDEVICE>());
            }
        }
        catch
        {
            // Teardown must not throw on the capture thread.
        }

        nint hwnd = Interlocked.Exchange(ref _hwnd, 0);
        if (hwnd != 0)
        {
            s_windows.TryRemove(hwnd, out _);
            NativeMethods.DestroyWindow(hwnd);
        }

        if (_classRegistered)
        {
            _classRegistered = false;
            NativeMethods.UnregisterClassW(WindowClassName, NativeMethods.GetModuleHandleW(null));
        }

        unsafe
        {
            if (_triggerBuffer != 0)
            {
                NativeMemory.Free((void*)_triggerBuffer);
                _triggerBuffer = 0;
            }

            if (_queueBuffer != 0)
            {
                NativeMemory.AlignedFree((void*)_queueBuffer);
                _queueBuffer = 0;
            }
        }
    }

    private static nint StaticWndProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == NativeMethods.WM_INPUT)
        {
            if (s_windows.TryGetValue(hWnd, out MouseCaptureSession? session))
            {
                session.OnReport(lParam);
            }

            return 0;
        }

        if (msg == NativeMethods.WM_INPUT_DEVICE_CHANGE)
        {
            if ((nint)wParam == NativeMethods.GIDC_REMOVAL && s_windows.TryGetValue(hWnd, out MouseCaptureSession? session)) session.OnUnplugged(lParam);
            return 0;
        }

        if (msg == NativeMethods.WM_DESTROY)
        {
            NativeMethods.PostQuitMessage(0);
            return 0;
        }

        return NativeMethods.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private void OnUnplugged(nint device)
    {
        // Windows may give the same handle to the next mouse, which then gets a number of its own.
        if (!_deviceIds.Remove(device, out int id)) return;
        lock (_gate) _unplugged.Add(id);
    }

    private void OnReport(nint lParam)
    {
        long timestamp = Stopwatch.GetTimestamp();

        if (TryReadTriggeringReport(lParam, out RawMouseReport trigger) && IsAccepted(trigger.Device))
        {
            var ev = new InputEvent(
                timestamp,
                DeviceIdFor(trigger.Device),
                trigger.DeltaX,
                trigger.DeltaY,
                trigger.ButtonFlags,
                StampKind.Own,
                InputSource.Mouse,
                _nextBatch++,
                BatchPlace: 0,
                BatchLength: 1,
                trigger.WheelDelta,
                trigger.RawButtons);

            Notify(Volatile.Read(ref _liveSink), ev);

            if (_recording)
            {
                lock (_gate)
                {
                    if (_recording)
                    {
                        AppendLocked(in ev);
                        if (trigger.IsAbsolute) _absolute++;
                    }
                }
            }
        }

        // Always empty the queue, so stale backlog does not leak into the next recording.
        ReadQueue();
    }

    private unsafe bool TryReadTriggeringReport(nint lParam, out RawMouseReport report)
    {
        report = default;
        if (_triggerBuffer == 0)
        {
            return false;
        }

        uint size = TriggerBufferBytes;
        uint got = NativeMethods.GetRawInputData(
            lParam, NativeMethods.RID_INPUT, _triggerBuffer, ref size, NativeMethods.RawInputHeaderSize);
        if (got == uint.MaxValue || got < NativeMethods.MouseRawInputSize)
        {
            lock (_gate) _unread++;
            return false;
        }

        return TryParseMouse((byte*)_triggerBuffer, (int)got, out report);
    }

    private unsafe void ReadQueue()
    {
        if (_queueBuffer == 0)
        {
            return;
        }

        byte* buffer = (byte*)_queueBuffer;
        for (int pass = 0; pass < MaxQueueReads; pass++)
        {
            uint size = QueueBufferBytes;
            uint count = NativeMethods.GetRawInputBuffer(_queueBuffer, ref size, NativeMethods.RawInputHeaderSize);
            if (count == 0)
            {
                break;
            }

            if (count == uint.MaxValue)
            {
                lock (_gate)
                {
                    _queueErrors++;
                }

                break;
            }

            long queueTimestamp = Stopwatch.GetTimestamp();
            int batchCount = 0;
            long offset = 0;
            bool corrupt = false;

            for (uint i = 0; i < count; i++)
            {
                if (offset + 8 > QueueBufferBytes)
                {
                    corrupt = true;
                    break;
                }

                byte* entry = buffer + offset;
                uint type = *(uint*)entry;
                uint dwSize = *(uint*)(entry + 4);
                if (dwSize < NativeMethods.RawInputHeaderSize || offset + dwSize > QueueBufferBytes)
                {
                    corrupt = true;
                    break;
                }

                if (type == NativeMethods.RIM_TYPEMOUSE &&
                    TryParseMouse(entry, (int)dwSize, out RawMouseReport report) &&
                    IsAccepted(report.Device))
                {
                    _batch[batchCount++] = report;
                }

                offset += ((long)dwSize + 7L) & ~7L;
            }

            if (corrupt)
            {
                lock (_gate)
                {
                    _damagedReports++;
                }
            }

            if (batchCount == 0)
            {
                if (corrupt)
                {
                    break;
                }

                continue;
            }

            int batch = _nextBatch++;
            byte batchLength = (byte)Math.Min(batchCount, byte.MaxValue);
            var sink = Volatile.Read(ref _liveSink);
            lock (_gate)
            {
                if (_recording || sink != null)
                {
                    for (int index = 0; index < batchCount; index++)
                    {
                        RawMouseReport report = _batch[index];
                        var ev = new InputEvent(
                            queueTimestamp,
                            DeviceIdFor(report.Device),
                            report.DeltaX,
                            report.DeltaY,
                            report.ButtonFlags,
                            StampKind.Shared,
                            InputSource.Mouse,
                            batch,
                            (byte)Math.Min(index, byte.MaxValue),
                            batchLength,
                            report.WheelDelta,
                            report.RawButtons);
                        if (_recording)
                        {
                            AppendLocked(in ev);
                            if (report.IsAbsolute) _absolute++;
                        }

                        Notify(sink, ev);
                    }
                }
            }

            if (corrupt)
            {
                break;
            }
        }
    }

    private static void Notify(Action<InputEvent>? sink, InputEvent ev)
    {
        try { sink?.Invoke(ev); }
        catch { /* A live listener must never break capture. */ }
    }

    private void AppendLocked(in InputEvent ev)
    {
        if (_events.Count >= MaxEvents)
        {
            _overflowCount++;
            return;
        }

        _events.Add(ev);
    }

    private bool IsAccepted(nint device)
    {
        int filter = Volatile.Read(ref _deviceFilter);
        return !_recording || filter < 0 || DeviceIdFor(device) == filter;
    }

    private int DeviceIdFor(nint device)
    {
        if (_deviceIds.TryGetValue(device, out int id))
        {
            return id;
        }

        id = _nextDevice++;
        _deviceIds[device] = id;
        return id;
    }

    private static unsafe bool TryParseMouse(byte* raw, int length, out RawMouseReport report)
    {
        report = default;
        if (length < NativeMethods.MouseRawInputSize)
        {
            return false;
        }

        if (*(uint*)raw != NativeMethods.RIM_TYPEMOUSE)
        {
            return false;
        }

        nint device = *(nint*)(raw + 8);
        ushort flags = *(ushort*)(raw + 24);
        ushort buttonFlags = *(ushort*)(raw + 28);
        ushort buttonData = *(ushort*)(raw + 30);
        uint rawButtons = *(uint*)(raw + 32);
        int lastX = *(int*)(raw + 36);
        int lastY = *(int*)(raw + 40);

        report = new RawMouseReport(device, flags, buttonFlags, buttonData, rawButtons, lastX, lastY);
        return true;
    }

    private readonly record struct RawMouseReport(
        nint Device,
        ushort Flags,
        ushort ButtonFlags,
        ushort ButtonData,
        uint RawButtonsValue,
        int LastX,
        int LastY)
    {
        public bool IsAbsolute => (Flags & NativeMethods.MOUSE_MOVE_ABSOLUTE) != 0;

        public int DeltaX => IsAbsolute ? 0 : LastX;

        public int DeltaY => IsAbsolute ? 0 : LastY;

        public short WheelDelta =>
            (ButtonFlags & (InputEvent.Wheel | InputEvent.HorizontalWheel)) != 0 ? unchecked((short)ButtonData) : (short)0;

        public uint RawButtons => RawButtonsValue;
    }
}
