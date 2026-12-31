using static PulseLab.Windows.System.EtwNative;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using PulseLab.Core;

namespace PulseLab.Windows.System;

public sealed record InterruptProbeResult(bool Success, string? Error, InterruptReport? Report, int ExitCode = 0);

/// <summary>
/// Measures kernel DPC and ISR activity through an ETW session of its own (system logger mode, DPC + INTERRUPT
/// flags, read as it runs), so other tools can keep the one "NT Kernel Logger". The address of a routine tells
/// which loaded driver it belongs to. What the samples mean is worked out by <see cref="InterruptAnalysis"/>. Requires administrator rights.
///
/// Event layout notes (verified against Windows 11 / .NET 10): the PerfInfo events arrive from
/// provider ce1dbfb4-137e-4da6-87b0-3f59aa102cbc; DPC payloads are InitialTime (QPC ticks) + Routine
/// (pointer), ISR payloads add ReturnValue, Vector and Reserved. With PROCESS_TRACE_MODE_RAW_TIMESTAMP
/// the event header TimeStamp is also in QPC ticks, so duration = TimeStamp - InitialTime.
/// </summary>
public static class InterruptProbe
{
    public const int MaxSamples = 2_000_000;

    private static readonly Guid PerfInfoGuid = new("ce1dbfb4-137e-4da6-87b0-3f59aa102cbc");

    private const uint EventTraceRealTimeMode = 0x00000100;
    private const uint EventTraceSystemLoggerMode = 0x02000000;
    private const uint EventTraceFlagDpc = 0x00000020;
    private const uint EventTraceFlagInterrupt = 0x00000040;

    private const uint ProcessTraceModeRealTime = 0x00000100;
    private const uint ProcessTraceModeRawTimestamp = 0x00001000;
    private const uint ProcessTraceModeEventRecord = 0x10000000;
    private const uint EventTraceControlStop = 1;

    private const int ErrorAccessDenied = 5;
    private const int ErrorNoSystemResources = 1450;

    public static InterruptProbeResult Measure(double seconds, string? note = null)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0.5 || seconds > 120)
        {
            return new InterruptProbeResult(false, "Measurement window must be between 0.5 and 120 seconds.", null, 2);
        }

        if (!OperatingSystem.IsWindows())
        {
            return new InterruptProbeResult(false, "ETW DPC/ISR measurement is only available on Windows.", null, 2);
        }

        if (!AffinityService.IsElevated())
        {
            return new InterruptProbeResult(false, "Administrator rights are required to record kernel events.", null, 5);
        }

        try
        {
            return MeasureCore(seconds, note);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return new InterruptProbeResult(false, "advapi32 ETW entry points are unavailable: " + ex.Message, null, 1);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            return new InterruptProbeResult(false, "Measurement failed: " + ex.Message, null, 1);
        }
    }

    /// <summary>USB stack driver names for this machine: the built-in list plus the services of present USB controllers.</summary>
    public static IReadOnlyList<string> BuildUsbStackDrivers(out string? controllerPlacement)
    {
        var drivers = new List<string>(InterruptAnalysis.DefaultUsbStackDrivers);
        controllerPlacement = null;
        int controllers = 0;
        try
        {
            foreach (AffinityDevice device in AffinityService.ListDevices())
            {
                if (device.Kind != UsbNodeKind.Controller)
                {
                    continue;
                }

                controllerPlacement = ++controllers == 1 ? device.PolicyText : "Multiple controllers. Check the USB map for the mouse path.";
                if (!string.IsNullOrWhiteSpace(device.Service) && !drivers.Contains(device.Service, StringComparer.OrdinalIgnoreCase))
                {
                    drivers.Add(device.Service);
                }
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException or UnauthorizedAccessException)
        {
            // Fall back to the built-in list.
        }

        return drivers;
    }

    private static InterruptProbeResult MeasureCore(double seconds, string? note)
    {
        using var turn = TraceTurn.Take();
        // From Windows 11 24H2 on, the addresses of drivers are hidden from processes without this privilege.
        try { Process.EnterDebugMode(); }
        catch (Win32Exception) { }

        DriverMap drivers = DriverMap.Load();
        if (drivers.Count == 0)
        {
            return new InterruptProbeResult(false, "Windows did not tell where its drivers are in memory, so no time can be assigned to them.", null, 1);
        }

        IReadOnlyList<string> usbStack = BuildUsbStackDrivers(out string? placement);
        const string name = TraceTurn.Drivers;
        var samples = new List<InterruptSample>(4096);
        bool truncated = false;
        long anomalies = 0;
        EventRecordCallback callback = (ref EVENT_RECORD record) =>
        {
            if (record.EventHeader.ProviderId != PerfInfoGuid || record.UserData == IntPtr.Zero || record.UserDataLength < 16)
            {
                return;
            }

            PerfInfoEvent sample;
            unsafe
            {
                // ETW owns the payload for the duration of this callback only.
                var payload = new ReadOnlySpan<byte>((void*)record.UserData, record.UserDataLength);
                if (!PerfInfoEvent.TryDecodeX64(record.EventHeader.Opcode, record.EventHeader.Version, payload, out sample))
                {
                    return;
                }
            }

            long elapsed = record.EventHeader.TimeStamp - sample.InitialTime;

            // A real DPC/ISR never runs for a whole second. Rare events at a buffer boundary can carry
            // a zero InitialTime or a clock-domain mismatch; skip those instead of poisoning the totals.
            if (sample.InitialTime <= 0 || elapsed < 0 || elapsed > Stopwatch.Frequency)
            {
                anomalies++;
                return;
            }

            if (samples.Count >= MaxSamples)
            {
                truncated = true;
                return;
            }

            samples.Add(new InterruptSample(
                record.ProcessorIndex & 0xFF,
                elapsed,
                sample.Kind,
                sample.Routine,
                drivers.Resolve(sample.Routine),
                sample.Vector,
                record.EventHeader.TimeStamp));
        };

        int offset = Marshal.SizeOf<EVENT_TRACE_PROPERTIES>();
        int size = offset + 2048;
        int cpus = Math.Max(1, Environment.ProcessorCount);
        nint memory = Marshal.AllocHGlobal(size);
        nint logger = memory + offset;
        var props = new EVENT_TRACE_PROPERTIES
        {
            Wnode = new() { BufferSize = (uint)size, Flags = WnodeTracedGuid, ClientContext = QpcClock, Guid = Guid.NewGuid() },
            BufferSize = 64,
            MinimumBuffers = (uint)Math.Max(16, cpus * 2),
            MaximumBuffers = (uint)Math.Max(64, cpus * 4),
            FlushTimer = 1,
            LogFileMode = EventTraceRealTimeMode | EventTraceSystemLoggerMode,
            EnableFlags = EventTraceFlagDpc | EventTraceFlagInterrupt,
            LoggerNameOffset = (uint)offset,
        };

        // Windows rejects a stop request without its size, name offset and name, and leaves the session running.
        void Initialize()
        {
            Marshal.StructureToPtr(props, memory, false);
            Marshal.Copy((name + '\0').ToCharArray(), 0, logger, name.Length + 1);
        }

        ulong session = 0, reader = ulong.MaxValue;
        bool started = false;
        uint processResult = 0, stopResult = 0;
        double measureSeconds;
        Exception? processException = null;
        Thread? consumer = null;
        try
        {
            Initialize();
            uint startResult = StartTraceW(out session, name, memory);
            if (startResult != 0)
            {
                string message = startResult == ErrorAccessDenied ? "Administrator rights are required to record kernel events."
                    : startResult == ErrorNoSystemResources ? "Windows allows eight programs to record kernel events at once. Close another tracing tool and try again."
                    : $"Could not start the kernel trace (error {startResult}).";
                return new InterruptProbeResult(false, message, null, (int)startResult);
            }

            started = true;
            var logfile = new EVENT_TRACE_LOGFILE
            {
                LoggerName = logger,
                ProcessTraceMode = ProcessTraceModeRealTime | ProcessTraceModeEventRecord | ProcessTraceModeRawTimestamp,
                EventCallback = Marshal.GetFunctionPointerForDelegate(callback),
            };
            reader = OpenTraceW(ref logfile);
            if (reader is ulong.MaxValue or 0)
            {
                return new InterruptProbeResult(false, $"Could not read the kernel trace (error {Marshal.GetLastWin32Error()}).", null, 1);
            }

            consumer = new Thread(() =>
            {
                try { processResult = ProcessTrace([reader], 1, IntPtr.Zero, IntPtr.Zero); }
                catch (Exception ex) { processException = ex; }
            })
            {
                IsBackground = true,
                Name = "PulseLab ETW consumer",
            };

            var clock = Stopwatch.StartNew();
            consumer.Start();
            while (clock.Elapsed.TotalSeconds < seconds)
            {
                double remaining = seconds - clock.Elapsed.TotalSeconds;
                Thread.Sleep((int)Math.Clamp(remaining * 1000.0, 1.0, 100.0));
            }

            measureSeconds = clock.Elapsed.TotalSeconds;
        }
        finally
        {
            if (started)
            {
                // Stopping the session ends ProcessTrace on the consumer thread.
                Initialize();
                stopResult = ControlTraceW(session, name, memory, EventTraceControlStop);
                props = Marshal.PtrToStructure<EVENT_TRACE_PROPERTIES>(memory);
            }

            if (reader is not (0 or ulong.MaxValue))
            {
                if (consumer?.IsAlive == true) consumer.Join(5000);
                CloseTrace(reader);
                if (consumer?.IsAlive == true) consumer.Join();
            }

            GC.KeepAlive(callback);
            Marshal.FreeHGlobal(memory);
        }

        // Part of a recording looks like a quiet PC, so there is no report from it.
        if (processException != null || processResult != 0 || stopResult != 0)
        {
            string problem = processException != null ? "Reading the kernel trace failed: " + processException.Message
                : processResult != 0 ? $"Reading the kernel trace ended early (error {processResult})."
                : $"The kernel trace could not be stopped (error {stopResult}).";
            return new InterruptProbeResult(false, problem + " Measure again.", null, processResult != 0 ? (int)processResult : stopResult != 0 ? (int)stopResult : 1);
        }

        InterruptReport report = InterruptAnalysis.Build(
            samples,
            Stopwatch.Frequency,
            measureSeconds,
            Environment.ProcessorCount,
            usbStack,
            DateTimeOffset.UtcNow,
            (int)Math.Min(int.MaxValue, props.EventsLost),
            string.IsNullOrWhiteSpace(note) ? null : note,
            truncated,
            placement,
            (int)Math.Min(int.MaxValue, props.RealTimeBuffersLost));

        if (anomalies > 0)
        {
            report = report with
            {
                Note = string.Join(" ", new[] { report.Note, $"{anomalies} event(s) with an implausible timestamp (negative or over 1 s) were skipped." }.Where(static s => !string.IsNullOrWhiteSpace(s))),
            };
        }

        return new InterruptProbeResult(true, null, report, 0);
    }

    private sealed class DriverMap
    {
        private readonly ulong[] _bases;
        private readonly string[] _names;

        public int Count => _bases.Length;

        private DriverMap(ulong[] bases, string[] names)
        {
            _bases = bases;
            _names = names;
        }

        public static DriverMap Load()
        {
            try
            {
                var pointers = new IntPtr[2048];
                if (!EnumDeviceDrivers(pointers, (uint)(pointers.Length * IntPtr.Size), out uint needed) || needed == 0)
                {
                    return new DriverMap([], []);
                }

                int count = (int)(needed / (uint)IntPtr.Size);
                if (count > pointers.Length)
                {
                    pointers = new IntPtr[count];
                    if (!EnumDeviceDrivers(pointers, (uint)(count * IntPtr.Size), out needed))
                    {
                        return new DriverMap([], []);
                    }
                }

                var pairs = new List<(ulong Base, string Name)>(count);
                var builder = new StringBuilder(260);
                for (int i = 0; i < count; i++)
                {
                    builder.Clear();
                    if (pointers[i] == IntPtr.Zero || GetDeviceDriverBaseNameW(pointers[i], builder, builder.Capacity) == 0)
                    {
                        continue;
                    }

                    pairs.Add(((ulong)pointers[i].ToInt64(), builder.ToString()));
                }

                pairs.Sort(static (a, b) => a.Base.CompareTo(b.Base));
                return new DriverMap(pairs.Select(static p => p.Base).ToArray(), pairs.Select(static p => p.Name).ToArray());
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                return new DriverMap([], []);
            }
        }

        /// <summary>Maps a kernel routine address to the loaded module with the nearest base at or below it.</summary>
        public string Resolve(ulong routine)
        {
            if (_bases.Length == 0 || routine == 0)
            {
                return "unknown";
            }

            int lo = 0;
            int hi = _bases.Length - 1;
            int best = -1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                if (_bases[mid] <= routine)
                {
                    best = mid;
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }

            return best >= 0 ? _names[best] : "unknown";
        }
    }

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDeviceDrivers([Out] IntPtr[] imageBase, uint bytesNeeded, out uint needed);

    [DllImport("psapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetDeviceDriverBaseNameW(IntPtr imageBase, StringBuilder baseName, int chars);
}
