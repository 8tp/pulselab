namespace PulseLab.Core;

public enum FindingKind
{
    /// <summary>PulseLab itself lost data. Nothing else in the run can be trusted.</summary>
    Overflow,
    ReadErrors,
    Empty,
    TooShort,
    Still,

    /// <summary>Reports stopped while the mouse was moving.</summary>
    Stopped,

    /// <summary>The mouse rested, or sent nothing, for most of the run.</summary>
    Brief,
    TooSlow,
    WrongRate,

    /// <summary>The usual interval is right but fewer reports arrived than that rate needs.</summary>
    LowRate,
    Queued,
    MultipleMice,

    /// <summary>Late reports while the mouse was moving.</summary>
    Late,

    /// <summary>Nothing late while the mouse was moving. A pause of the hand does not count against the mouse.</summary>
    Clean,
}

/// <summary>
/// The one thing worth saying about a run, checked from "the data is unusable" to "nothing wrong".
/// A long stop is checked before the average rate, because an average hides it.
/// </summary>
public sealed record RunFinding(FindingKind Kind, double Value = 0)
{
    /// <summary>A stop must be long in absolute terms and compared with the mouse's own interval.</summary>
    public const double StopMinMs = 10.0;
    public const double StopMinPeriods = 5.0;

    /// <summary>Clock and firmware tolerances are well under 1%. This leaves room for a late start.</summary>
    public const double FullRateShare = 0.98;

    /// <summary>True when the numbers describe the capture or the hand, not the mouse.</summary>
    public bool Repeat => Kind < FindingKind.Stopped ||
        Kind is FindingKind.Brief or FindingKind.TooSlow or FindingKind.WrongRate or FindingKind.Queued or FindingKind.MultipleMice;

    public static RunFinding For(DeliveryStats m, RunIssue flags, double? targetRateHz = null)
    {
        ArgumentNullException.ThrowIfNull(m);

        if (flags.HasFlag(RunIssue.ReportsLost)) return new(FindingKind.Overflow);
        if (m.QueueErrors > 0 || m.DamagedReports > 0) return new(FindingKind.ReadErrors, m.QueueErrors + m.DamagedReports);
        if (m.ReportCount == 0) return new(FindingKind.Empty);
        // A run made almost entirely of queued reports has few intervals. The queue is the finding.
        if (m.BufferedShare <= 0.2 && flags.HasFlag(RunIssue.TooFewReports)) return new(FindingKind.TooShort);
        if (m.MovingReportCount == 0) return new(FindingKind.Still);

        double stop = 0, rest = 0;
        foreach (LateReport late in m.LateReports)
        {
            if (late.Moving) stop = Math.Max(stop, late.IntervalMs);
            else rest += late.IntervalMs;
        }

        if (stop >= Math.Max(StopMinMs, StopMinPeriods * m.PeriodMs)) return new(FindingKind.Stopped, stop);
        if (flags.HasFlag(RunIssue.LittleMovement)) return new(FindingKind.Brief, m.MovingMs);
        if (flags.HasFlag(RunIssue.SlowHand)) return new(FindingKind.TooSlow);
        if (flags.HasFlag(RunIssue.OtherRate)) return new(FindingKind.WrongRate, m.PeriodRateHz);
        if (flags.HasFlag(RunIssue.ManyQueued) || flags.HasFlag(RunIssue.NoPeriod)) return new(FindingKind.Queued, m.BufferedShare);

        double expected = targetRateHz is > 0 ? targetRateHz.Value : m.PeriodRateHz;
        // A resting mouse sends nothing, so time spent at rest is not a missing report.
        double delivered = m.SpanMs > rest ? m.ReportCount * 1000.0 / (m.SpanMs - rest) : 0;
        if (expected > 0 && delivered < FullRateShare * expected) return new(FindingKind.LowRate, expected);
        if (flags.HasFlag(RunIssue.SecondMouse)) return new(FindingKind.MultipleMice);
        return m.LateMovingCount > 0 ? new(FindingKind.Late, m.LateMovingCount) : new(FindingKind.Clean);
    }
}
