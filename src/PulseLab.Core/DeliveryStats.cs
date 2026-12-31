using System.Text.Json.Serialization;

namespace PulseLab.Core;

/// <summary>A time without reports longer than two periods. Seconds is when the late report arrived.</summary>
/// <param name="Timed">False when a report from the queue lies on either side. The time is then no interval, but nothing came during it.</param>
public readonly record struct LateReport(double Seconds, double IntervalMs, bool Moving, bool Timed = true);

/// <summary>
/// The numbers of one run for the busiest mouse. Times are measured on the PC, from one report to the
/// next. They are neither the mouse's own polling rate nor the delay from click to screen.
/// </summary>
public sealed record DeliveryStats
{
    /// <summary>The time between two reports at the rate of the mouse, see <see cref="MouseRate"/>.</summary>
    public double PeriodMs { get; init; }
    public double PeriodRateHz { get; init; }

    /// <summary>The rate is one that USB allows. Otherwise it is only what was measured.</summary>
    public bool KnownRate { get; init; }

    /// <summary>How far the intervals are from the period on average, as a share of it. Pauses of the hand are left out.</summary>
    public double TimingError { get; init; }

    public double MedianMs { get; init; }
    public double IqrMs { get; init; }
    public double P01Ms { get; init; }
    public double P95Ms { get; init; }
    public double P99Ms { get; init; }
    public double P999Ms { get; init; }
    public double LongestMs { get; init; }

    public int ReportCount { get; init; }

    /// <summary>Pairs of neighbouring reports that could be timed.</summary>
    public int IntervalCount { get; init; }

    /// <summary>Pairs left out because a report came from the queue, or because the clock did not move forward.</summary>
    public int SkippedQueuedCount { get; init; }
    public int SkippedClockCount { get; init; }

    /// <summary>Reports per second from the first report to the last.</summary>
    public double ReportRateHz { get; init; }

    /// <summary>Reports per second over the whole recording, including the time before and after.</summary>
    public double WindowRateHz { get; init; }

    /// <summary>Intervals shorter than half a period.</summary>
    public int EarlyCount { get; init; }
    public double EarlyShare { get; init; }

    /// <summary>Times without reports longer than two periods, also those next to a report from the queue.</summary>
    public int LateCount { get; init; }

    /// <summary>Late reports around a pause of the hand. They do not count against the mouse.</summary>
    public int LatePausedCount { get; init; }

    /// <summary>All other late reports, including the doubtful ones.</summary>
    public int LateMovingCount => LateCount - LatePausedCount;

    /// <summary>Share of intervals longer than three periods.</summary>
    public double FarLateShare { get; init; }

    /// <summary>Reports that were picked up from the queue and have no time of their own.</summary>
    public int BufferedReportCount { get; init; }
    public double BufferedShare { get; init; }
    public int LargestBatch { get; init; }

    /// <summary>At least ten intervals, and at least 95 % of the reports have a time of their own.</summary>
    public bool TimingTrusted { get; init; }

    public int QueueErrors { get; init; }
    public int DamagedReports { get; init; }

    /// <summary>Distance the mouse reported, |dx| + |dy| over all reports.</summary>
    public long PointerCounts { get; init; }
    public int MovingReportCount { get; init; }

    /// <summary>How long the mouse was moving, late reports included and pauses of the hand left out.</summary>
    public double MovingMs { get; init; }

    /// <summary>From the first report to the last. Below the rate of the mouse, some reports had nothing to say.</summary>
    public double CountsPerSecond { get; init; }
    public double CountsPerMovingReport { get; init; }

    public InputSource PrimarySource { get; init; }
    public int PrimaryDeviceId { get; init; }
    public double SpanMs { get; init; }
    public double CaptureDurationMs { get; init; }

    /// <summary>Reports of every mouse that moved, busiest first.</summary>
    public IReadOnlyList<int> ReportsPerDevice { get; init; } = [];
    public IReadOnlyList<double> IntervalsMs { get; init; } = [];

    /// <summary>What <see cref="LateCount"/> counts, in time order. Left out of JSON output.</summary>
    [JsonIgnore]
    public IReadOnlyList<LateReport> LateReports { get; init; } = [];
}
