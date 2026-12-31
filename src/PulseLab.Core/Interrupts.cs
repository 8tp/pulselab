using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PulseLab.Core;

/// <summary>Kernel DPC/ISR event kinds as emitted by the PerfInfo provider in a kernel trace.</summary>
public enum InterruptEventKind
{
    /// <summary>Ordinary deferred procedure call (event type 68).</summary>
    Dpc,

    /// <summary>Threaded DPC (event type 66).</summary>
    ThreadedDpc,

    /// <summary>Timer DPC (event type 69).</summary>
    TimerDpc,

    /// <summary>Interrupt service routine (event type 67 or message-signaled type 50).</summary>
    Isr,
}

/// <summary>
/// One measured DPC or ISR event. ElapsedTicks is in QPC ticks (exit time minus entry time), EndTicks is the exit
/// time. Without it nothing can be said about which routine interrupted which.
/// </summary>
public readonly record struct InterruptSample(
    int Cpu,
    long ElapsedTicks,
    InterruptEventKind Kind,
    ulong Routine,
    string Driver,
    ushort Vector = 0,
    long EndTicks = 0);

/// <summary>Common PerfInfo fields in the payloads of a Windows x64 kernel trace.</summary>
public readonly record struct PerfInfoEvent(InterruptEventKind Kind, long InitialTime, ulong Routine, ushort Vector)
{
    public static bool TryDecodeX64(byte opcode, byte version, ReadOnlySpan<byte> payload, out PerfInfoEvent result)
    {
        result = default;
        InterruptEventKind? kind = opcode switch
        {
            50 or 67 => InterruptEventKind.Isr,
            66 => InterruptEventKind.ThreadedDpc,
            68 => InterruptEventKind.Dpc,
            69 => InterruptEventKind.TimerDpc,
            _ => null,
        };
        if (kind is null || payload.Length < 16)
        {
            return false;
        }

        // ISR v2 has ReturnValue (u8), Vector (u16), Reserved (u8) after the routine.
        // ISR_MSI additionally carries MessageNumber (u32). Earlier ISR versions lack Vector.
        ushort vector = kind == InterruptEventKind.Isr && version == 2 && payload.Length >= 20
            ? BinaryPrimitives.ReadUInt16LittleEndian(payload[17..])
            : (ushort)0;
        result = new PerfInfoEvent(kind.Value, BinaryPrimitives.ReadInt64LittleEndian(payload),
            BinaryPrimitives.ReadUInt64LittleEndian(payload[8..]), vector);
        return true;
    }
}

public sealed record InterruptDriverStat(
    string Driver,
    int DpcCount,
    int IsrCount,
    double TotalMs,
    double MaxMs,
    double ShareOfTotal,
    IReadOnlyList<string> Routines);

public sealed record InterruptCpuStat(
    int Cpu,
    int DpcCount,
    int IsrCount,
    double DpcMs,
    double IsrMs,
    double TotalMs);

public sealed record InterruptSlowEvent(
    int Cpu,
    InterruptEventKind Kind,
    string Driver,
    double ElapsedMs,
    ulong Routine);

public enum InterruptFindingLevel
{
    Info,
    Ok,
    Warn,
    Bad,
}

public sealed record InterruptFinding(string Id, InterruptFindingLevel Level, string Title, string Detail);

public sealed record InterruptCpuChoice(int Cpu, double InterferenceMs, double UsbStackMs, bool Selected);

public sealed record InterruptLayoutSuggestion(
    IReadOnlyList<int> SuggestedCpus,
    string CurrentPlacement,
    string Rationale,
    IReadOnlyList<InterruptCpuChoice> Candidates);

/// <summary>Aggregated result of one ETW DPC/ISR measurement window. Serialised to JSON by the elevated helper.</summary>
public sealed record InterruptReport
{
    public int SchemaVersion { get; init; } = 1;
    public DateTimeOffset CollectedUtc { get; init; }
    public double DurationSeconds { get; init; }
    public long QpcFrequency { get; init; }
    public int LogicalProcessors { get; init; }
    public int DpcCount { get; init; }
    public int IsrCount { get; init; }
    public int EventsLost { get; init; }

    /// <summary>Whole trace buffers that were lost. Each one held many events, so they are not part of the event count.</summary>
    public int BuffersLost { get; init; }
    public double TotalDpcMs { get; init; }
    public double TotalIsrMs { get; init; }
    public double TotalMs { get; init; }
    public double MaxEventMs { get; init; }
    public double? UsbStackMs { get; init; }
    public IReadOnlyList<InterruptDriverStat> Drivers { get; init; } = [];
    public IReadOnlyList<InterruptCpuStat> Cpus { get; init; } = [];
    public IReadOnlyList<InterruptSlowEvent> Slowest { get; init; } = [];
    public IReadOnlyList<InterruptFinding> Findings { get; init; } = [];
    public IReadOnlyList<string> UsbStackDriversSeen { get; init; } = [];
    public IReadOnlyList<string> UsbStackDriversConfigured { get; init; } = [];
    public InterruptLayoutSuggestion? Suggestion { get; init; }
    public string? Note { get; init; }
    public bool Truncated { get; init; }
}

[JsonSerializable(typeof(InterruptReport))]
internal partial class InterruptJsonContext : JsonSerializerContext
{
}

/// <summary>JSON transport for the helper-to-app hand-off. Uses the source-generated context so Core stays AOT-clean.</summary>
public static class InterruptReportJson
{
    public static string Serialize(InterruptReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return JsonSerializer.Serialize(report, InterruptJsonContext.Default.InterruptReport);
    }

    public static InterruptReport Deserialize(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        return JsonSerializer.Deserialize(json, InterruptJsonContext.Default.InterruptReport)
            ?? throw new InvalidDataException("Interrupt report JSON is empty.");
    }
}

/// <summary>
/// Works out what recorded DPC and ISR events mean: totals for each driver and CPU, which drivers stand out,
/// and which CPUs were quiet. It reads and writes nothing itself.
/// </summary>
public static class InterruptAnalysis
{
    public const int MaxDriverRows = 12;
    public const int MaxSlowestEvents = 10;

    /// <summary>A non-USB driver must take at least this much DPC/ISR time before it is marked.</summary>
    public const double BusyDriverMinMs = 1.0;

    /// <summary>...and this share of all measured DPC/ISR time.</summary>
    public const double BusyDriverMinShare = 0.05;

    /// <summary>Single DPC/ISR events above this duration are flagged as slow.</summary>
    public const double SlowEventWarnMs = 1.0;

    /// <summary>Single DPC/ISR events above this duration get an informational note.</summary>
    public const double SlowEventInfoMs = 0.5;

    /// <summary>Known USB host-controller, hub and HID stack drivers (case-insensitive, ".sys" optional).</summary>
    public static readonly IReadOnlyList<string> DefaultUsbStackDrivers =
    [
        "usbxhci.sys",
        "usbport.sys",
        "usbhub3.sys",
        "usbhub.sys",
        "usbccgp.sys",
        "usbehci.sys",
        "usbuhci.sys",
        "usbohci.sys",
        "usbd.sys",
        "hidusb.sys",
        "hidclass.sys",
        "mouhid.sys",
        "mshidkmdf.sys",
    ];

    /// <summary>
    /// Many drivers run their interrupt work inside this framework, the USB 3 controller driver among them.
    /// Its time belongs to one of them, but the trace does not say to which.
    /// </summary>
    public const string SharedFramework = "wdf01000.sys";

    private static bool IsShared(string driver) => driver.Equals(SharedFramework, StringComparison.OrdinalIgnoreCase);

    public static bool IsUsbStackDriver(string driver, IReadOnlyCollection<string>? usbStackDrivers = null)
    {
        string name = DriverStem(driver);
        if (name.Length == 0)
        {
            return false;
        }

        IReadOnlyCollection<string> set = usbStackDrivers ?? DefaultUsbStackDrivers;
        foreach (string candidate in set)
        {
            if (string.Equals(name, DriverStem(candidate), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string DriverStem(string? driver)
    {
        string normalized = NormalizeDriver(driver);
        return normalized.EndsWith(".sys", StringComparison.OrdinalIgnoreCase) ? normalized[..^4] : normalized;
    }

    public static InterruptReport Build(
        IReadOnlyList<InterruptSample> samples,
        long qpcFrequency,
        double durationSeconds,
        int logicalProcessors,
        IReadOnlyCollection<string>? usbStackDrivers = null,
        DateTimeOffset? collectedUtc = null,
        int eventsLost = 0,
        string? note = null,
        bool truncated = false,
        string? currentPlacement = null,
        int buffersLost = 0)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (qpcFrequency <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(qpcFrequency), "QPC frequency must be positive.");
        }

        int cpus = Math.Max(1, logicalProcessors);
        var usbConfigured = new List<string>();
        foreach (string candidate in usbStackDrivers ?? DefaultUsbStackDrivers)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }

            string normalized = NormalizeDriver(candidate);
            if (!usbConfigured.Contains(normalized, StringComparer.OrdinalIgnoreCase))
            {
                usbConfigured.Add(normalized);
            }
        }

        var driverAcc = new Dictionary<string, DriverAccumulator>(StringComparer.OrdinalIgnoreCase);
        var cpuAcc = new Dictionary<int, CpuAccumulator>();
        var slowest = new List<SlowEventInternal>();
        int dpcCount = 0;
        int isrCount = 0;
        long totalDpcTicks = 0;
        long totalIsrTicks = 0;
        long maxTicks = 0;
        int slowCount = 0;

        long[] own = OwnTicks(samples);
        for (int i = 0; i < own.Length; i++)
        {
            InterruptSample sample = samples[i];
            long ticks = own[i];
            bool isr = sample.Kind == InterruptEventKind.Isr;
            string driver = NormalizeDriver(sample.Driver);
            if (driver.Length == 0)
            {
                driver = "unknown";
            }

            if (isr)
            {
                isrCount++;
                totalIsrTicks += ticks;
            }
            else
            {
                dpcCount++;
                totalDpcTicks += ticks;
            }

            if (ticks > maxTicks)
            {
                maxTicks = ticks;
            }

            if (TicksToMs(ticks, qpcFrequency) > SlowEventWarnMs) slowCount++;

            if (!driverAcc.TryGetValue(driver, out DriverAccumulator? d))
            {
                d = new DriverAccumulator(driver);
                driverAcc[driver] = d;
            }

            d.Add(isr, ticks, sample.Routine);

            if (!cpuAcc.TryGetValue(sample.Cpu, out CpuAccumulator? c))
            {
                c = new CpuAccumulator();
                cpuAcc[sample.Cpu] = c;
            }

            c.Add(isr, ticks);

            if (slowest.Count < MaxSlowestEvents || ticks > slowest[^1].ElapsedTicks)
            {
                slowest.Add(new SlowEventInternal(sample.Cpu, sample.Kind, driver, ticks, sample.Routine));
                slowest.Sort(static (a, b) => b.ElapsedTicks.CompareTo(a.ElapsedTicks));
                if (slowest.Count > MaxSlowestEvents)
                {
                    slowest.RemoveAt(slowest.Count - 1);
                }
            }
        }

        double totalDpcMs = TicksToMs(totalDpcTicks, qpcFrequency);
        double totalIsrMs = TicksToMs(totalIsrTicks, qpcFrequency);
        double totalMs = totalDpcMs + totalIsrMs;

        List<InterruptDriverStat> drivers = driverAcc.Values
            .OrderByDescending(static d => d.TotalTicks)
            .ThenByDescending(static d => d.Count)
            .ThenBy(static d => d.Driver, StringComparer.OrdinalIgnoreCase)
            .Take(MaxDriverRows)
            .Select(d => new InterruptDriverStat(
                d.Driver,
                d.DpcCount,
                d.IsrCount,
                Round(TicksToMs(d.TotalTicks, qpcFrequency)),
                Round(TicksToMs(d.MaxTicks, qpcFrequency)),
                totalMs > 0 ? TicksToMs(d.TotalTicks, qpcFrequency) / totalMs : 0.0,
                d.TopRoutines()))
            .ToList();

        int highestCpu = cpus - 1;
        foreach (int cpu in cpuAcc.Keys)
        {
            if (cpu > highestCpu)
            {
                highestCpu = cpu;
            }
        }

        var cpusList = new List<InterruptCpuStat>(highestCpu + 1);
        for (int cpu = 0; cpu <= highestCpu; cpu++)
        {
            if (cpuAcc.TryGetValue(cpu, out CpuAccumulator? c))
            {
                double dpcMs = TicksToMs(c.DpcTicks, qpcFrequency);
                double isrMs = TicksToMs(c.IsrTicks, qpcFrequency);
                cpusList.Add(new InterruptCpuStat(cpu, c.DpcCount, c.IsrCount, Round(dpcMs), Round(isrMs), Round(dpcMs + isrMs)));
            }
            else
            {
                cpusList.Add(new InterruptCpuStat(cpu, 0, 0, 0.0, 0.0, 0.0));
            }
        }

        List<string> usbSeen = driverAcc.Values
            .Where(d => IsUsbStackDriver(d.Driver, usbConfigured))
            .OrderByDescending(static d => d.TotalTicks)
            .ThenBy(static d => d.Driver, StringComparer.OrdinalIgnoreCase)
            .Select(static d => d.Driver)
            .ToList();

        var usbCpuTicks = new long[highestCpu + 1];
        var nonUsbCpuTicks = new long[highestCpu + 1];
        for (int i = 0; i < own.Length; i++)
        {
            InterruptSample sample = samples[i];
            if (sample.Cpu < 0 || sample.Cpu >= usbCpuTicks.Length)
            {
                continue;
            }

            long ticks = own[i];
            if (IsUsbStackDriver(sample.Driver, usbConfigured))
            {
                usbCpuTicks[sample.Cpu] += ticks;
            }
            else
            {
                nonUsbCpuTicks[sample.Cpu] += ticks;
            }
        }

        InterruptLayoutSuggestion suggestion = BuildSuggestion(
            highestCpu + 1,
            usbCpuTicks,
            nonUsbCpuTicks,
            qpcFrequency,
            usbSeen.Count > 0,
            currentPlacement);

        var slowEvents = slowest
            .Select(s => new InterruptSlowEvent(s.Cpu, s.Kind, s.Driver, Round(TicksToMs(s.ElapsedTicks, qpcFrequency)), s.Routine))
            .ToList();

        double usbMs = TicksToMs(usbCpuTicks.Sum(), qpcFrequency);
        List<InterruptFinding> findings = BuildFindings(
            samples.Count,
            totalDpcMs,
            totalIsrMs,
            totalMs,
            durationSeconds,
            drivers,
            usbSeen,
            usbMs,
            slowEvents,
            slowCount,
            eventsLost,
            buffersLost,
            truncated,
            note);

        return new InterruptReport
        {
            SchemaVersion = 3,
            CollectedUtc = collectedUtc ?? DateTimeOffset.UtcNow,
            DurationSeconds = Round(durationSeconds),
            QpcFrequency = qpcFrequency,
            LogicalProcessors = logicalProcessors,
            DpcCount = dpcCount,
            IsrCount = isrCount,
            EventsLost = eventsLost,
            BuffersLost = buffersLost,
            TotalDpcMs = Round(totalDpcMs),
            TotalIsrMs = Round(totalIsrMs),
            TotalMs = Round(totalMs),
            MaxEventMs = Round(TicksToMs(maxTicks, qpcFrequency)),
            Drivers = drivers,
            Cpus = cpusList,
            Slowest = slowEvents,
            Findings = findings,
            UsbStackDriversSeen = usbSeen,
            UsbStackMs = usbMs,
            UsbStackDriversConfigured = usbConfigured,
            Suggestion = suggestion,
            Note = note,
            Truncated = truncated,
        };
    }

    /// <summary>
    /// An interrupt can stop another routine on the same processor. That time belongs to the inner routine alone,
    /// otherwise the totals count it twice and the driver that was stopped looks slow.
    /// </summary>
    private static long[] OwnTicks(IReadOnlyList<InterruptSample> samples)
    {
        var own = new long[samples.Count];
        var order = new List<int>(samples.Count);
        for (int i = 0; i < own.Length; i++)
        {
            own[i] = Math.Max(0, samples[i].ElapsedTicks);
            if (own[i] > 0 && samples[i].EndTicks > 0) order.Add(i);
        }

        // Outer routines first. With equal times the outer one was recorded later, because it ended later.
        static long Start(in InterruptSample s) => s.EndTicks - s.ElapsedTicks;
        order.Sort((a, b) =>
        {
            InterruptSample x = samples[a], y = samples[b];
            int result = x.Cpu.CompareTo(y.Cpu);
            if (result == 0) result = Start(x).CompareTo(Start(y));
            if (result == 0) result = y.EndTicks.CompareTo(x.EndTicks);
            return result != 0 ? result : b.CompareTo(a);
        });

        var running = new Stack<int>();
        foreach (int i in order)
        {
            InterruptSample inner = samples[i];
            while (running.TryPeek(out int top) && (samples[top].Cpu != inner.Cpu || samples[top].EndTicks <= Start(inner))) running.Pop();
            if (running.TryPeek(out int outer)) own[outer] -= Math.Min(inner.EndTicks, samples[outer].EndTicks) - Start(inner);
            running.Push(i);
        }

        return own;
    }

    /// <summary>Formats a kernel routine address the same way on every machine.</summary>
    public static string FormatRoutine(ulong routine) => "0x" + routine.ToString("X", CultureInfo.InvariantCulture);

    private static InterruptLayoutSuggestion BuildSuggestion(
        int cpuCount,
        long[] usbCpuTicks,
        long[] nonUsbCpuTicks,
        long qpcFrequency,
        bool usbSeen,
        string? currentPlacement)
    {
        int count = Math.Max(1, cpuCount);
        int want = count >= 16 ? 2 : 1;
        if (count <= 2)
        {
            want = 1;
        }

        var choices = new List<(int Cpu, double InterferenceMs, double UsbMs)>(count);
        for (int cpu = 0; cpu < count; cpu++)
        {
            double interference = TicksToMs(cpu < nonUsbCpuTicks.Length ? nonUsbCpuTicks[cpu] : 0, qpcFrequency);
            double usb = TicksToMs(cpu < usbCpuTicks.Length ? usbCpuTicks[cpu] : 0, qpcFrequency);
            choices.Add((cpu, interference, usb));
        }

        // Prefer CPUs that are not CPU 0: Windows routes clock and housekeeping interrupts there.
        bool skipCpu0 = count > 2;
        List<(int Cpu, double InterferenceMs, double UsbMs)> ranked = choices
            .Where(c => !skipCpu0 || c.Cpu != 0)
            .OrderBy(static c => c.InterferenceMs)
            .ThenBy(static c => c.Cpu)
            .ToList();
        if (ranked.Count < want)
        {
            ranked = choices.OrderBy(static c => c.InterferenceMs).ThenBy(static c => c.Cpu).ToList();
            skipCpu0 = false;
        }

        List<int> picked = ranked.Take(want).Select(static c => c.Cpu).OrderBy(static c => c).ToList();
        var selected = new HashSet<int>(picked);

        var ordered = ranked.Select(c => new InterruptCpuChoice(c.Cpu, Round(c.InterferenceMs), Round(c.UsbMs), selected.Contains(c.Cpu))).ToList();
        if (skipCpu0)
        {
            foreach (var c in choices.Where(static c => c.Cpu == 0))
            {
                ordered.Add(new InterruptCpuChoice(c.Cpu, Round(c.InterferenceMs), Round(c.UsbMs), false));
            }
        }

        string rationale = usbSeen
            ? $"CPU {string.Join(", ", picked)} had the least work outside the USB driver list. This ranking does not establish which controller handles the mouse or whether changing affinity would help."
            : "No named USB stack driver appeared. These CPUs had the least measured activity, but there is no evidence for changing mouse affinity.";
        if (skipCpu0)
        {
            rationale += " CPU 0 is skipped because Windows routes clock and housekeeping interrupts there.";
        }

        return new InterruptLayoutSuggestion(
            picked,
            string.IsNullOrWhiteSpace(currentPlacement) ? "Windows default (no explicit affinity)" : currentPlacement,
            rationale,
            ordered);
    }

    public static bool AboveThresholds(InterruptDriverStat d, IReadOnlyList<string> usbSeen) =>
        !usbSeen.Contains(d.Driver, StringComparer.OrdinalIgnoreCase) && !IsShared(d.Driver) &&
        d.TotalMs >= BusyDriverMinMs && d.ShareOfTotal >= BusyDriverMinShare;

    private static List<InterruptFinding> BuildFindings(
        int sampleCount,
        double totalDpcMs,
        double totalIsrMs,
        double totalMs,
        double durationSeconds,
        IReadOnlyList<InterruptDriverStat> drivers,
        IReadOnlyList<string> usbSeen,
        double usbMs,
        List<InterruptSlowEvent> slowEvents,
        int slowCount,
        int eventsLost,
        int buffersLost,
        bool truncated,
        string? note)
    {
        var findings = new List<InterruptFinding>();
        if (sampleCount == 0)
        {
            findings.Add(new InterruptFinding(
                "no-events",
                InterruptFindingLevel.Warn,
                "No DPC or ISR events were recorded",
                "The kernel trace started but delivered no DPC or ISR events. Close other tracing tools and measure again."));
            return findings;
        }

        if (drivers.Count > 0)
        {
            InterruptDriverStat top = drivers[0];
            findings.Add(new InterruptFinding(
                "top-driver",
                InterruptFindingLevel.Info,
                $"Most DPC/ISR time: {top.Driver}",
                $"{top.TotalMs:0.0} ms across {top.DpcCount + top.IsrCount:N0} events ({top.ShareOfTotal * 100.0:0.0}% of all DPC/ISR time; longest single event {top.MaxMs:0.000} ms)."));
        }

        int marked = 0;
        foreach (InterruptDriverStat d in drivers)
        {
            if (marked >= 3)
            {
                break;
            }

            if (!AboveThresholds(d, usbSeen))
            {
                continue;
            }

            marked++;
            findings.Add(new InterruptFinding(
                "busy-driver",
                InterruptFindingLevel.Warn,
                $"High DPC/ISR share for {d.Driver}",
                $"{d.TotalMs:0.0} ms of DPC/ISR work ({d.ShareOfTotal * 100.0:0.0}% of measured DPC/ISR time, longest {d.MaxMs:0.000} ms). This share alone cannot tell whether the driver delayed a mouse report."));
        }

        if (marked == 0)
        {
            findings.Add(new InterruptFinding(
                "busy-driver",
                InterruptFindingLevel.Ok,
                "No driver outside the USB list reached both thresholds",
                $"No driver outside the USB list took at least {BusyDriverMinMs:0.0} ms and {BusyDriverMinShare * 100.0:0}% of DPC/ISR time in this window."));
        }

        if (slowEvents.Count > 0)
        {
            InterruptSlowEvent worst = slowEvents[0];
            string kind = worst.Kind == InterruptEventKind.Isr ? "ISR" : "DPC";
            if (worst.ElapsedMs >= SlowEventInfoMs)
            {
                bool warn = worst.ElapsedMs > SlowEventWarnMs;
                findings.Add(new InterruptFinding(
                    "slow-event",
                    warn ? InterruptFindingLevel.Warn : InterruptFindingLevel.Info,
                    $"{(warn ? "Slow" : "Notable")} {kind}: {worst.Driver} took {worst.ElapsedMs:0.000} ms",
                    $"Longest single event: {kind} on CPU {worst.Cpu} by {worst.Driver} ({FormatRoutine(worst.Routine)}). " +
                    (warn
                        ? $"Single DPC/ISR events above {SlowEventWarnMs:0.#} ms can hold a core long enough to delay a mouse report; this window had {slowCount} such event(s)."
                        : $"Single events above {SlowEventWarnMs:0.#} ms are worth a second look; none crossed that line in this window.")));
            }
            else
            {
                findings.Add(new InterruptFinding(
                    "slow-event",
                    InterruptFindingLevel.Ok,
                    $"Longest single DPC/ISR event: {worst.ElapsedMs:0.000} ms",
                    $"{worst.Driver} on CPU {worst.Cpu}. Every measured event stayed below {SlowEventInfoMs:0.#} ms."));
            }
        }

        if (usbSeen.Count > 0)
        {
            findings.Add(new InterruptFinding(
                "usb-stack",
                InterruptFindingLevel.Ok,
                "USB stack active: " + string.Join(", ", usbSeen.Take(4)),
                $"{usbMs:0.0} ms of USB controller/hub DPC and ISR work was recorded ({usbMs / Math.Max(totalMs, 0.0001) * 100.0:0.0}% of measured DPC/ISR time)."));
        }
        else
        {
            findings.Add(new InterruptFinding(
                "no-usb-stack",
                drivers.Any(static d => IsShared(d.Driver)) ? InterruptFindingLevel.Info : InterruptFindingLevel.Warn,
                "No named USB stack driver appeared",
                "Shared framework drivers can handle USB work. This trace cannot identify the mouse interrupt. Try measuring again while moving the mouse."));
        }

        if (eventsLost > 0 || buffersLost > 0)
        {
            findings.Add(new InterruptFinding(
                "events-lost",
                InterruptFindingLevel.Warn,
                $"ETW dropped {eventsLost:N0} event(s) and {buffersLost:N0} buffer(s)",
                "The trace buffers could not keep up, so the measured DPC/ISR time is a lower bound. Close other tracing tools and try a shorter window."));
        }

        if (truncated)
        {
            findings.Add(new InterruptFinding(
                "sample-cap",
                InterruptFindingLevel.Warn,
                "Sample limit reached",
                "PulseLab stopped storing individual events once its buffer was full; totals cover only the events that were stored."));
        }

        double shareOfOneCore = durationSeconds > 0 ? totalMs / (durationSeconds * 1000.0) : 0.0;
        if (shareOfOneCore > 0.5)
        {
            findings.Add(new InterruptFinding(
                "heavy-load",
                InterruptFindingLevel.Info,
                $"DPC/ISR work used {shareOfOneCore * 100.0:0.0}% of one core",
                $"{totalDpcMs:0.0} ms DPC and {totalIsrMs:0.0} ms ISR over {durationSeconds:0.0} s. Close background load for a cleaner measurement."));
        }

        if (!string.IsNullOrWhiteSpace(note))
        {
            findings.Add(new InterruptFinding("note", InterruptFindingLevel.Info, "Measurement note", note));
        }

        return findings;
    }

    private static string NormalizeDriver(string? driver)
    {
        if (string.IsNullOrWhiteSpace(driver))
        {
            return string.Empty;
        }

        string name = driver.Trim();
        return name.EndsWith(".sys", StringComparison.OrdinalIgnoreCase) ? name[..^4] + ".sys" : name;
    }

    private static double TicksToMs(long ticks, long qpcFrequency) => qpcFrequency > 0 ? ticks * 1000.0 / qpcFrequency : 0.0;

    private static double Round(double value) => Math.Round(value, 4, MidpointRounding.AwayFromZero);

    private sealed class DriverAccumulator(string driver)
    {
        private readonly Dictionary<ulong, int> _routines = [];

        public string Driver { get; } = driver;
        public int DpcCount { get; private set; }
        public int IsrCount { get; private set; }
        public long TotalTicks { get; private set; }
        public long MaxTicks { get; private set; }
        public int Count { get; private set; }

        public void Add(bool isr, long ticks, ulong routine)
        {
            Count++;
            if (isr)
            {
                IsrCount++;
            }
            else
            {
                DpcCount++;
            }

            TotalTicks += ticks;
            if (ticks > MaxTicks)
            {
                MaxTicks = ticks;
            }

            _routines.TryGetValue(routine, out int seen);
            _routines[routine] = seen + 1;
        }

        public IReadOnlyList<string> TopRoutines() =>
            _routines.OrderByDescending(static kv => kv.Value).ThenByDescending(static kv => kv.Key).Take(4).Select(static kv => FormatRoutine(kv.Key)).ToList();
    }

    private sealed class CpuAccumulator
    {
        public int DpcCount { get; private set; }
        public int IsrCount { get; private set; }
        public long DpcTicks { get; private set; }
        public long IsrTicks { get; private set; }

        public void Add(bool isr, long ticks)
        {
            if (isr)
            {
                IsrCount++;
                IsrTicks += ticks;
            }
            else
            {
                DpcCount++;
                DpcTicks += ticks;
            }
        }
    }

    private sealed record SlowEventInternal(int Cpu, InterruptEventKind Kind, string Driver, long ElapsedTicks, ulong Routine);
}
