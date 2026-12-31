namespace PulseLab.Core;

/// <summary>
/// Turns recorded reports into the numbers of a run. The same reports and clock frequency give the
/// same numbers on every PC, so saved runs can be worked out again. See docs/measurement-model.md.
/// </summary>
public static class DeliveryAnalysis
{
    /// <summary>Fewer intervals than this give no score.</summary>
    public const int MinimumIntervals = 32;

    /// <summary>A mouse that keeps reporting without a movement for longer than this is at rest.</summary>
    private const double RestMs = 50;

    /// <summary>With fewer reports timed one by one, the run is not trusted.</summary>
    public const double OwnStampShare = 0.95;
    private const int TrustedIntervals = 10;

    /// <param name="portRateHz">How often Windows asks the mouse, if that is known.</param>
    public static DeliveryStats Run(
        IReadOnlyList<InputEvent> events,
        long qpcFrequency,
        long captureDurationTicks = 0,
        int queueErrors = 0,
        int damagedReports = 0,
        int? portRateHz = null)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(qpcFrequency);

        double ticksToMs = 1000.0 / qpcFrequency;

        var counts = new Dictionary<(InputSource Source, int DeviceId), int>();
        foreach (InputEvent e in events)
        {
            var key = (e.Source, e.DeviceId);
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }

        if (counts.Count == 0)
        {
            return new DeliveryStats
            {
                LargestBatch = 1,
                QueueErrors = queueErrors,
                DamagedReports = damagedReports,
                CaptureDurationMs = Math.Max(0, captureDurationTicks) * ticksToMs,
            };
        }

        // The busiest mouse is the one under test.
        (InputSource Source, int DeviceId) primary = counts
            .OrderByDescending(static kv => kv.Value)
            .ThenBy(static kv => kv.Key.DeviceId)
            .ThenBy(static kv => kv.Key.Source)
            .First()
            .Key;

        int reportCount = counts[primary];
        int queued = 0, skippedForQueue = 0, skippedForClock = 0, movingReports = 0;
        int inBatch = 0, largestBatch = 1; // Reports of this mouse. Another one can share the batch.
        long firstTicks = 0, lastTicks = 0, totalCounts = 0;
        InputEvent prev = default;
        var intervals = new List<double>(reportCount - 1);
        // Gaps next to a report from the queue. They cannot be timed, but a long one is still a time without any report.
        var gaps = new List<(int EndReport, long EndTicks, double Ms)>();
        // Neighbours in the interval list need not be neighbours in the recording: a skipped pair may
        // lie between them. Remember which report ended each interval.
        var endReports = new int[intervals.Capacity];
        var endTicks = new long[intervals.Capacity];
        var pointerCounts = new long[reportCount];
        var resting = new bool[reportCount];
        long lastMovement = long.MinValue;
        int report = 0;

        foreach (InputEvent e in events)
        {
            if (e.Source != primary.Source || e.DeviceId != primary.DeviceId)
            {
                continue;
            }

            if (!e.HasOwnStamp)
            {
                queued++;
            }

            inBatch = report > 0 && e.Batch == prev.Batch ? inBatch + 1 : 1;
            largestBatch = Math.Max(largestBatch, inBatch);

            long countsInReport = Math.Abs((long)e.Dx) + Math.Abs((long)e.Dy);
            pointerCounts[report] = countsInReport;
            totalCounts += countsInReport;
            if (countsInReport > 0)
            {
                movingReports++;
                lastMovement = e.Ticks;
            }

            resting[report] = lastMovement == long.MinValue || (e.Ticks - lastMovement) * ticksToMs > RestMs;

            if (report == 0)
            {
                firstTicks = e.Ticks;
            }
            else if (TimingRules.CanTime(in prev, in e))
            {
                endReports[intervals.Count] = report;
                endTicks[intervals.Count] = e.Ticks - firstTicks;
                intervals.Add((e.Ticks - prev.Ticks) * ticksToMs);
            }
            else if (TimingRules.SkippedForQueue(in prev, in e))
            {
                skippedForQueue++;
                gaps.Add((report, e.Ticks - firstTicks, (e.Ticks - prev.Ticks) * ticksToMs));
            }
            else
            {
                skippedForClock++;
            }

            lastTicks = e.Ticks;
            prev = e;
            report++;
        }

        double spanMs = Math.Max(0, (double)(lastTicks - firstTicks) * ticksToMs);
        double durationMs = captureDurationTicks > 0 ? captureDurationTicks * ticksToMs : spanMs;
        double queuedShare = (double)queued / reportCount;

        var stats = new DeliveryStats
        {
            ReportCount = reportCount,
            BufferedReportCount = queued,
            BufferedShare = queuedShare,
            LargestBatch = largestBatch,
            SkippedQueuedCount = skippedForQueue,
            SkippedClockCount = skippedForClock,
            ReportRateHz = spanMs > 0 ? (reportCount - 1) / (spanMs / 1000.0) : 0.0,
            WindowRateHz = durationMs > 0 ? reportCount / (durationMs / 1000.0) : 0.0,
            QueueErrors = queueErrors,
            DamagedReports = damagedReports,
            PrimarySource = primary.Source,
            PrimaryDeviceId = primary.DeviceId,
            SpanMs = spanMs,
            CaptureDurationMs = durationMs,
            ReportsPerDevice = counts.Values.OrderByDescending(static v => v).ToArray(),
            PointerCounts = totalCounts,
            MovingReportCount = movingReports,
            CountsPerSecond = spanMs > 0 ? totalCounts / (spanMs / 1000.0) : 0.0,
            CountsPerMovingReport = movingReports > 0 ? (double)totalCounts / movingReports : 0.0,
        };
        if (intervals.Count == 0)
        {
            return stats;
        }

        double[] sorted = [.. intervals];
        Array.Sort(sorted);
        (double period, bool knownRate) = MouseRate.Find(intervals, portRateHz);
        double periodRate = period > 0 ? 1000.0 / period : 0.0;

        int early = 0, farLate = 0, paused = 0;
        double movingMs = 0, off = 0;
        var late = new List<LateReport>();
        for (int i = 0; period > 0 && i < intervals.Count; i++)
        {
            double interval = intervals[i];
            if (interval < period * 0.5) early++;
            if (interval > period * 3.0) farLate++;
            bool moving = !resting[endReports[i]];
            bool pause = false;
            if (interval > period * 2.0)
            {
                pause = IsPause(i, intervals, endReports, pointerCounts, periodRate);
                moving = !pause;
                late.Add(new LateReport(endTicks[i] * ticksToMs / 1000.0, interval, moving));
            }

            if (pause) paused++;
            else off += Math.Abs(interval - period) / period;
            if (moving) movingMs += interval;
        }

        int timedOnes = sorted.Length - paused;
        foreach (var gap in gaps)
        {
            if (period <= 0 || gap.Ms <= period * 2.0) continue;
            bool moving = pointerCounts[gap.EndReport - 1] != 0 || pointerCounts[gap.EndReport] != 0;
            if (!moving) paused++;
            late.Add(new LateReport(gap.EndTicks * ticksToMs / 1000.0, gap.Ms, moving, Timed: false));
        }

        if (gaps.Count > 0) late.Sort(static (a, b) => a.Seconds.CompareTo(b.Seconds));
        return stats with
        {
            PeriodMs = period,
            PeriodRateHz = periodRate,
            KnownRate = knownRate,
            TimingError = timedOnes > 0 ? off / timedOnes : 0.0,
            MedianMs = Percentile(sorted, 0.50),
            IqrMs = Percentile(sorted, 0.75) - Percentile(sorted, 0.25),
            P01Ms = Percentile(sorted, 0.01),
            P95Ms = Percentile(sorted, 0.95),
            P99Ms = Percentile(sorted, 0.99),
            P999Ms = Percentile(sorted, 0.999),
            LongestMs = late.Aggregate(sorted[^1], static (longest, l) => Math.Max(longest, l.IntervalMs)),
            EarlyCount = early,
            EarlyShare = (double)early / sorted.Length,
            FarLateShare = (double)farLate / sorted.Length,
            IntervalCount = sorted.Length,
            LateCount = late.Count,
            LatePausedCount = paused,
            MovingMs = movingMs,
            IntervalsMs = intervals,
            LateReports = late,
            TimingTrusted = sorted.Length >= TrustedIntervals && 1 - queuedShare >= OwnStampShare,
        };
    }

    /// <summary>
    /// A resting or crawling hand leaves the mouse nothing to send. Only the movement around the late
    /// report decides. Its own length must not: a stalled PC would then excuse itself.
    /// </summary>
    private static bool IsPause(int i, List<double> intervals, int[] endReports, long[] counts, double periodRate)
    {
        int end = endReports[i];
        long left = counts[end - 1];
        long right = counts[end];
        if (left == 0 && right == 0)
        {
            return true;
        }

        // Otherwise the hand must be slow on both sides: at most one count next to the late report,
        // and two unbroken intervals before and after it. Where the recording begins or ends there
        // can be fewer, and those decide.
        int first = Math.Max(0, i - 2), last = Math.Min(intervals.Count - 1, i + 2);
        if (left > 1 || right > 1 || endReports[last] - endReports[first] != last - first ||
            (i < 2 && endReports[first] != 1) || (last < i + 2 && endReports[last] != counts.Length - 1))
        {
            return false;
        }

        double slow = RunIssues.SlowHandShare * periodRate;
        return IsSlow(first, i) && IsSlow(i + 1, last + 1);

        // The counts of a report belong to the interval that it ends.
        bool IsSlow(int from, int to)
        {
            double ms = 0;
            long moved = 0;
            for (int k = from; k < to; k++) (ms, moved) = (ms + intervals[k], moved + counts[endReports[k]]);
            return moved == 0 || moved * 1000.0 < slow * ms;
        }
    }

    /// <summary>Percentile of an ascending list, with a straight line between neighbours (p from 0 to 1).</summary>
    public static double Percentile(IReadOnlyList<double> sorted, double p)
    {
        ArgumentNullException.ThrowIfNull(sorted);
        return sorted.Count == 0 ? 0.0 : At(sorted, Math.Clamp(p, 0.0, 1.0) * (sorted.Count - 1));
    }

    private static double At(IReadOnlyList<double> sorted, double position)
    {
        int lo = (int)Math.Floor(position);
        int hi = Math.Min(lo + 1, sorted.Count - 1);
        double part = position - lo;
        return sorted[lo] * (1.0 - part) + sorted[hi] * part;
    }
}
