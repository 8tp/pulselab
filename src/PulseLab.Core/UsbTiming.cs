namespace PulseLab.Core;

/// <summary>Three streams on one clock. They are not matched with each other, so they give no delay.</summary>
public sealed record UsbTimingReport(
    long Frequency, long DurationTicks, long[] UsbTicks, long[] MouseApcTicks, long[] ReceiptTicks,
    int Buffered, int RawErrors, long EventsLost, long BuffersLost, bool Truncated,
    uint UcxEnableError, uint UsbPortEnableError, uint Win32kEnableError, int UcxCount, int UsbPortCount,
    int? SelectedMouse = null, long[]? DeviceInterruptTicks = null, long[]? MotionTicks = null, long[]? LateTicks = null)
{
    public int SchemaVersion => 2;
    public MotionOverlap? Motion => MotionTicks == null ? null :
        MotionOverlap.Calculate(DurationTicks, MotionTicks, DeviceInterruptTicks ?? UsbTicks, MouseApcTicks);

    public string Scope => "USB bulk/interrupt and Win32k MouseInputApc are system-wide. " +
        (SelectedMouse.HasValue ? "Direct WM_INPUT filtered to the selected collection. " : "Direct WM_INPUT for all mice. ") +
        (DeviceInterruptTicks == null ? "Overlap uses all USB. " : "Overlap uses interrupt IN on the selected physical device, including sibling interfaces. ") +
        "Relative QPC ticks. No packet pairing.";
    public bool Incomplete => EventsLost != 0 || BuffersLost != 0 || Truncated || RawErrors != 0;
    public double Seconds => (double)DurationTicks / Frequency;

    public static readonly Guid Ucx = new("36da592d-e43a-4e28-af6f-4bc57c5a11e8");
    public static readonly Guid UsbPort = new("c88a4ef5-d048-4013-9408-e04b7db2814a");
    public static readonly Guid Win32k = new("8c416c79-d49b-4f01-a467-e56d3aa8234c");

    // Match only the exact descriptors in the Windows provider manifests. Do not inspect transferred data.
    public static bool IsCompletion(Guid provider, ushort id, byte version, byte opcode) =>
        (provider == Ucx && id == 27 && version <= 1 && opcode == 2) ||
        (provider == UsbPort && version == 0 && (id, opcode) is (70, 26) or (71, 27));

    public static bool IsMouseApc(Guid provider, ushort id, byte version, byte opcode) =>
        provider == Win32k && id == 234 && version == 0 && opcode == 0;

    public static long[] Align(IEnumerable<long> stamps, long origin, long duration) =>
        stamps.Where(t => t >= origin && t - origin < duration).Select(t => t - origin).Order().ToArray();

    /// <summary>
    /// The late reports of one mouse, by the same rule as in a timing run, on the clock of the recording. One that waited in a
    /// queue has no time of its own to mark.
    /// </summary>
    public static long[] FindLate(IReadOnlyList<InputEvent> events, long frequency, long origin, long duration)
    {
        var stats = DeliveryAnalysis.Run(events, frequency, duration);
        if (stats.LateReports.Count == 0) return [];
        long first = events.First(e => e.Source == stats.PrimarySource && e.DeviceId == stats.PrimaryDeviceId).Ticks;
        return Align(stats.LateReports.Where(l => l is { Moving: true, Timed: true }).Select(l => first + (long)Math.Round(l.Seconds * frequency)), origin, duration);
    }

    /// <summary>When the report before this one came.</summary>
    public long Before(long report)
    {
        int i = Array.BinarySearch(ReceiptTicks, report);
        if (i < 0) i = ~i;
        while (i > 0 && ReceiptTicks[i - 1] >= report) i--;
        return i == 0 ? 0 : ReceiptTicks[i - 1];
    }

    public static int[] Histogram(IEnumerable<long> ticks, long duration, int columns) => Histogram(ticks, 0, duration, columns);

    public static int[] Histogram(IEnumerable<long> ticks, long from, long duration, int columns)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(duration);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);
        var result = new int[columns];
        foreach (long t in ticks)
            if (t >= from && t - from < duration) result[Math.Min(columns - 1, (int)((double)(t - from) / duration * columns))]++;
        return result;
    }
}

/// <summary>Coincidence in equal-duration windows. No estimate of packet delay or causation.</summary>
public sealed record MotionOverlap(int Windows, int WithMotion, int WithMotionAndUsb, int WithMotionAndApc,
    int WithoutMotionWithUsb)
{
    public static MotionOverlap Calculate(long duration, long[] motion, long[] usb, long[] apc)
    {
        const int windows = 200;
        int[] Bins(long[] lane) => UsbTimingReport.Histogram(lane, duration, windows);
        var moves = Bins(motion);
        var bus = Bins(usb);
        var windowsMouse = Bins(apc);
        int active = 0, both = 0, marked = 0, idleBus = 0;
        for (int i = 0; i < windows; i++)
        {
            if (moves[i] > 0)
            {
                active++;
                if (bus[i] > 0) both++;
                if (windowsMouse[i] > 0) marked++;
            }
            else if (bus[i] > 0) idleBus++;
        }
        return new(windows, active, both, marked, idleBus);
    }
}
