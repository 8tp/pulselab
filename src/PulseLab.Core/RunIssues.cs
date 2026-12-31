namespace PulseLab.Core;

/// <summary>Finds what a reader has to know before trusting a run.</summary>
public static class RunIssues
{
    /// <summary>The measured rate may differ this much from the rate the mouse was set to.</summary>
    public const double RateTolerance = 0.25;

    /// <summary>A hand that gives fewer counts than this share of the rate leaves reports with nothing to say.</summary>
    public const double SlowHandShare = 0.75;

    /// <summary>Below this rate any movement is fast enough.</summary>
    public const double SlowHandMinimumHz = 500.0;

    /// <summary>
    /// The mouse has to move for at least this share of the recording. Who moves less gets fewer late reports, by a fifth at most,
    /// and <see cref="ChangeTest"/> takes no difference of this size for an effect.
    /// </summary>
    public const double MovingShare = 0.8;

    /// <summary>These say something about the mouse or its settings. The numbers are as good as without them.</summary>
    public const RunIssue Hints = RunIssue.OtherRate | RunIssue.BelowPortRate | RunIssue.UnusualRate;

    public static RunIssue Find(TraceData data, DeliveryStats stats)
    {
        ArgumentNullException.ThrowIfNull(data);
        return Find(stats, data.Metadata.TargetRateHz, data.Metadata.PortRateHz) | (data.OverflowCount > 0 ? RunIssue.ReportsLost : RunIssue.None);
    }

    /// <param name="targetRateHz">The rate the mouse was set to. Null for Auto.</param>
    /// <param name="portRateHz">How often its USB port is asked. Null when it is not known.</param>
    public static RunIssue Find(DeliveryStats stats, double? targetRateHz = null, double? portRateHz = null)
    {
        ArgumentNullException.ThrowIfNull(stats);

        var issues = RunIssue.None;
        void Add(RunIssue issue, bool found)
        {
            if (found) issues |= issue;
        }

        Add(RunIssue.TooFewReports, stats.IntervalCount < DeliveryAnalysis.MinimumIntervals);
        Add(RunIssue.ManyQueued, stats.ReportCount > 1 && 1 - stats.BufferedShare < DeliveryAnalysis.OwnStampShare);
        Add(RunIssue.NoPeriod, stats.PeriodMs <= 0);
        Add(RunIssue.UnusualRate, stats.PeriodMs > 0 && !stats.KnownRate);
        Add(RunIssue.SecondMouse, stats.ReportsPerDevice.Count > 1 && stats.ReportsPerDevice[1] >= 10 &&
            stats.ReportsPerDevice[1] >= stats.ReportsPerDevice[0] * 0.05);

        Add(RunIssue.LittleMovement, stats.PeriodMs > 0 && stats.MovingMs < MovingShare * stats.CaptureDurationMs);

        bool declared = targetRateHz is > 0;
        double rate = declared ? targetRateHz!.Value : stats.PeriodRateHz;
        Add(RunIssue.SlowHand, rate >= SlowHandMinimumHz && stats.ReportCount > 1 && stats.CountsPerSecond < SlowHandShare * rate);
        Add(RunIssue.OtherRate, declared && stats.PeriodRateHz > 0 && Math.Abs(rate - stats.PeriodRateHz) / stats.PeriodRateHz > RateTolerance);
        Add(RunIssue.BelowPortRate, !declared && stats.PeriodRateHz > 0 && stats.PeriodRateHz < (1 - RateTolerance) * portRateHz);
        return issues;
    }

    public static IReadOnlyList<string> Describe(RunIssue issues) =>
        [.. Texts.Where(text => issues.HasFlag(text.Issue)).Select(text => text.Text)];

    private static readonly (RunIssue Issue, string Text)[] Texts =
    [
        (RunIssue.ReportsLost, "PulseLab's buffer was full and it lost some reports."),
        (RunIssue.SecondMouse, "More than one mouse moved during the run."),
        (RunIssue.TooFewReports, $"Fewer than {DeliveryAnalysis.MinimumIntervals} intervals could be timed."),
        (RunIssue.ManyQueued, "Many reports arrived in batches and share one time."),
        (RunIssue.NoPeriod, "No regular interval was found."),
        (RunIssue.UnusualRate, "The reports fit none of the rates that USB allows, so the measured rate is used. This is normal over Bluetooth."),
        (RunIssue.OtherRate, "The measured rate differs by more than 25 % from the rate the mouse was set to."),
        (RunIssue.SlowHand, "The mouse moved too slowly to fill every report. Move faster for the whole run."),
        (RunIssue.LittleMovement, "The mouse moved for less than 80 % of the recording."),
        (RunIssue.BelowPortRate, "The USB port allows a much higher rate than the mouse sent. If the mouse is set to a higher rate, record again with that rate."),
    ];
}
