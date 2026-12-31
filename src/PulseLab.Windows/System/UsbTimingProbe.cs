using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using PulseLab.Core;
using PulseLab.Windows.Devices;
using PulseLab.Windows.Capture;
using static PulseLab.Windows.System.EtwNative;

namespace PulseLab.Windows.System;

public static class UsbTimingProbe
{
    private const int Limit = 300_000;
    private const uint RealTime = 0x100;
    private const uint RawEventRecords = 0x10001000;

    public static string CollectionKey(MouseDeviceInfo device) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(device.RawPath.ToUpperInvariant())));

    public static unsafe UsbTimingReport Measure(int seconds, CancellationToken token = default, string? selection = null)
    {
        if (seconds is < 1 or > 15) throw new ArgumentOutOfRangeException(nameof(seconds));
        if (!AffinityService.IsElevated()) throw new UnauthorizedAccessException("USB ETW requires administrator rights.");
        using var turn = TraceTurn.Take();
        using var mouse = new MouseCaptureSession();
        mouse.Start();
        var selected = selection == null ? null : mouse.Devices.SingleOrDefault(d => CollectionKey(d) == selection)
            ?? throw new InvalidOperationException("Selected mouse is no longer available.");
        var route = selected == null ? null : UsbMapProbe.Route(selected);
        var matcher = route == null ? null : new UsbRouteMatcher(route);
        mouse.PrepareRecording();
        var usb = new List<(long Time, bool Ucx, bool Device)>(8192);
        var apc = new List<long>(8192);
        bool truncated = false;
        EventRecordCallback callback = (ref EVENT_RECORD record) =>
        {
            ref var h = ref record.EventHeader;
            bool modernProvider = h.ProviderId == UsbTimingReport.Ucx;
            int width = (h.Flags & 0x60) switch { 0x20 => 4, 0x40 => 8, _ => 0 };
            ReadOnlySpan<byte> metadata = record.UserData == 0 ? [] :
                new ReadOnlySpan<byte>((void*)record.UserData, record.UserDataLength);
            if (modernProvider) matcher?.Observe(h.Id, h.Version, h.Opcode, width, metadata);
            if (UsbTimingReport.IsCompletion(h.ProviderId, h.Id, h.Version, h.Opcode))
            {
                if (usb.Count == Limit) truncated = true;
                else usb.Add((h.TimeStamp, modernProvider, matcher?.Matches(modernProvider, width, metadata) == true));
            }
            else if (UsbTimingReport.IsMouseApc(h.ProviderId, h.Id, h.Version, h.Opcode))
            {
                if (apc.Count == Limit) truncated = true;
                else apc.Add(h.TimeStamp);
            }
        };

        const string name = TraceTurn.Usb;
        int offset = Marshal.SizeOf<EVENT_TRACE_PROPERTIES>();
        int size = offset + 2048;
        nint mem = Marshal.AllocHGlobal(size);
        nint logger = mem + offset;
        var props = new EVENT_TRACE_PROPERTIES
        {
            Wnode = new() { BufferSize = (uint)size, Flags = WnodeTracedGuid, ClientContext = QpcClock, Guid = Guid.NewGuid() },
            BufferSize = 64, MinimumBuffers = 32, MaximumBuffers = 256,
            FlushTimer = 1, LogFileMode = RealTime, LoggerNameOffset = (uint)offset,
        };
        void Initialize()
        {
            Marshal.StructureToPtr(props, mem, false);
            Marshal.Copy((name + '\0').ToCharArray(), 0, logger, name.Length + 1);
        }

        ulong handle = 0, reader = ulong.MaxValue;
        bool started = false;
        Thread? consumer = null;
        uint process = 0, stop = 0;
        uint ucx, port, win;
        CaptureResult capture;
        try
        {
            Initialize();
            uint status = StartTraceW(out handle, name, mem);
            if (status != 0) throw new Win32Exception((int)status);
            started = true;
            var file = new EVENT_TRACE_LOGFILE
            {
                LoggerName = logger, ProcessTraceMode = RealTime | RawEventRecords,
                EventCallback = Marshal.GetFunctionPointerForDelegate(callback),
            };
            reader = OpenTraceW(ref file);
            if (reader is ulong.MaxValue or 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            consumer = new Thread(() => process = ProcessTrace([reader], 1, 0, 0))
                { Name = "PulseLab USB ETW", IsBackground = true };
            consumer.Start();
            uint Enable(Guid provider, ulong keywords) => EnableTraceEx2(handle, provider, 1, 5, keywords, 0, 2000, 0);
            ucx = Enable(UsbTimingReport.Ucx, matcher == null ? 0x40ul : 0x8041ul); // Headers + rundown + lifecycle
            port = Enable(UsbTimingReport.UsbPort, 1); // legacy Diagnostic
            win = Enable(UsbTimingReport.Win32k, 0x800000); // MessagePumpInternalAndInput
            if (ucx != 0 && port != 0) throw new Win32Exception((int)ucx);
            mouse.StartRecording(selected?.Index ?? -1);
            token.WaitHandle.WaitOne(TimeSpan.FromSeconds(seconds));
            capture = mouse.StopRecording();
            token.ThrowIfCancellationRequested();
        }
        finally
        {
            if (started)
            {
                Initialize();
                stop = ControlTraceW(handle, name, mem, 1);
                if (stop != 0) { Initialize(); stop = ControlTraceW(0, name, mem, 1); }
                props = Marshal.PtrToStructure<EVENT_TRACE_PROPERTIES>(mem);
            }
            if (reader is not (0 or ulong.MaxValue))
            {
                if (consumer?.IsAlive == true) consumer.Join(3000);
                CloseTrace(reader);
                if (consumer?.IsAlive == true) consumer.Join();
            }
            GC.KeepAlive(callback);
            Marshal.FreeHGlobal(mem);
            if (stop != 0) throw new Win32Exception((int)stop, $"ETW stop failed for {name} ({stop}).");
        }
        if (process != 0) throw new Win32Exception((int)process);
        long start = mouse.RecordingOrigin, duration = capture.DurationTicks;
        long[] Align(IEnumerable<long> ticks) => UsbTimingReport.Align(ticks, start, duration);
        var completions = Align(usb.Select(x => x.Time));
        int modern = usb.Count(x => x.Ucx && x.Time >= start && x.Time - start < duration);
        bool stable = selected != null && route != null && matcher?.Available == true &&
            props.EventsLost == 0 && props.RealTimeBuffersLost == 0 && !truncated &&
            route.SameAttachment(UsbMapProbe.Route(selected));
        return new(capture.QpcFrequency, duration, completions, Align(apc),
            Align(capture.Events.Where(e => e.HasOwnStamp).Select(e => e.Ticks)),
            capture.Events.Count(e => !e.HasOwnStamp),
            capture.QueueErrors + capture.DamagedReports + capture.OverflowCount,
            props.EventsLost, props.RealTimeBuffersLost, truncated, ucx, port, win, modern, completions.Length - modern,
            selected?.Index, stable ? Align(usb.Where(x => x.Device).Select(x => x.Time)) : null,
            Align(capture.Events.Where(e => e.HasOwnStamp && e.Moved).Select(e => e.Ticks)),
            selected == null ? null : UsbTimingReport.FindLate(capture.Events, capture.QpcFrequency, start, duration));
    }
}
