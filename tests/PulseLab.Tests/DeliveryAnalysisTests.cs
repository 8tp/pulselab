using PulseLab.Core;

namespace PulseLab.Tests;

public class DeliveryAnalysisTests
{
    private const long Freq = SyntheticTrace.DefaultQpcFrequency; // 10 MHz -> 1 tick = 0.0001 ms

    [Fact]
    public void Steady_1000Hz_IsClean()
    {
        IReadOnlyList<InputEvent> events = SyntheticTrace.GenerateMouse(rateHz: 1000, seconds: 10, SyntheticProfile.Steady);
        DeliveryStats m = DeliveryAnalysis.Run(events, Freq);

        Assert.Equal(10_000, m.ReportCount);
        Assert.Equal(9_999, m.IntervalCount);
        Assert.Equal(1.0, m.PeriodMs, 6);
        Assert.Equal(1000.0, m.PeriodRateHz, 6);
        Assert.Equal(1.0, m.MedianMs, 6);
        Assert.Equal(0.0, m.IqrMs, 6);
        Assert.Equal(0, m.LateCount);
        Assert.Equal(0, m.EarlyCount);
        Assert.Equal(0.0, m.EarlyShare, 6);
        Assert.Equal(0.0, m.FarLateShare, 6);
        Assert.Equal(0.0, m.BufferedShare, 6);
        Assert.Equal(1, m.LargestBatch);
        Assert.True(m.KnownRate);
        Assert.Equal(0.0, m.TimingError, 9);
        Assert.True(m.TimingTrusted);
        Assert.Equal(RunIssue.None, RunIssues.Find(m, targetRateHz: 1000));
        Assert.Empty(RunIssues.Describe(RunIssue.None));
    }

    [Fact]
    public void Steady_8000Hz_IsClean()
    {
        IReadOnlyList<InputEvent> events = SyntheticTrace.GenerateMouse(rateHz: 8000, seconds: 2, SyntheticProfile.Steady);
        DeliveryStats m = DeliveryAnalysis.Run(events, Freq);

        Assert.Equal(16_000, m.ReportCount);
        Assert.Equal(15_999, m.IntervalCount);
        Assert.Equal(0.125, m.PeriodMs, 6);
        Assert.Equal(8000.0, m.PeriodRateHz, 6);
        Assert.Equal(0.125, m.MedianMs, 6);
        Assert.True(m.TimingTrusted);
        Assert.Equal(RunIssue.None, RunIssues.Find(m, targetRateHz: 8000));
    }

    [Fact]
    public void Jittery_KeepsThePeriod_AndShowsSpread()
    {
        IReadOnlyList<InputEvent> events = SyntheticTrace.GenerateMouse(rateHz: 1000, seconds: 10, SyntheticProfile.Jittery, seed: 42);
        DeliveryStats m = DeliveryAnalysis.Run(events, Freq);

        Assert.Equal(1000.0, m.PeriodRateHz, 9);
        Assert.InRange(m.TimingError, 0.06, 0.07); // the mean of a normal spread of 8 %
        Assert.True(m.IqrMs > 0.0);
        Assert.True(m.P01Ms < m.PeriodMs);
        Assert.True(m.P99Ms > m.PeriodMs);
        Assert.Equal(9_999, m.IntervalCount);
        Assert.Equal(0, m.SkippedClockCount);
        Assert.Equal(0, m.SkippedQueuedCount);
        Assert.True(m.TimingTrusted);
    }

    [Fact]
    public void Dropping_MakesReportsLate()
    {
        IReadOnlyList<InputEvent> events = SyntheticTrace.GenerateMouse(rateHz: 1000, seconds: 10, SyntheticProfile.Dropping);
        DeliveryStats m = DeliveryAnalysis.Run(events, Freq);

        Assert.Equal(9_700, m.ReportCount);
        Assert.Equal(9_699, m.IntervalCount);
        Assert.Equal(1.0, m.PeriodMs, 6);
        Assert.Equal(99, m.LateCount); // the final dropped group sits at the end and has no successor
        Assert.Equal(4.0, m.LongestMs, 6);
        Assert.Equal(99.0 / 9699.0, m.FarLateShare, 6);
        Assert.Equal(0, m.EarlyCount);
        Assert.True(m.TimingTrusted);
    }

    [Fact]
    public void Bursty_CountsTheQueue_AndIsNotTrusted()
    {
        IReadOnlyList<InputEvent> events = SyntheticTrace.GenerateMouse(rateHz: 1000, seconds: 10, SyntheticProfile.Bursty);
        DeliveryStats m = DeliveryAnalysis.Run(events, Freq);

        Assert.Equal(10_800, m.ReportCount);
        Assert.Equal(800, m.BufferedReportCount);
        Assert.Equal(4, m.LargestBatch); // the first report of each burst of five has its own time
        Assert.Equal(800.0 / 10_800.0, m.BufferedShare, 6);
        Assert.Equal(1_000, m.SkippedQueuedCount);
        Assert.Equal(9_799, m.IntervalCount);
        Assert.False(m.TimingTrusted);
        Assert.Equal(200, m.LateMovingCount); // nothing comes for five periods after each batch
        Assert.Equal(5.0, m.LongestMs, 6);
        Assert.Equal(RunIssue.ManyQueued, RunIssues.Find(m));
    }

    [Fact]
    public void TwoMice_TheBusiestIsMeasured_AndTheOtherIsNoted()
    {
        var events = new List<InputEvent>();
        events.AddRange(SyntheticTrace.GenerateMouse(rateHz: 1000, seconds: 1, SyntheticProfile.Steady, deviceId: 0));
        events.AddRange(SyntheticTrace.GenerateMouse(rateHz: 100, seconds: 1, SyntheticProfile.Steady, deviceId: 1));

        DeliveryStats m = DeliveryAnalysis.Run(events, Freq);

        Assert.Equal(0, m.PrimaryDeviceId);
        Assert.Equal(1000, m.ReportCount);
        Assert.Equal(999, m.IntervalCount);
        Assert.Equal([1000, 100], m.ReportsPerDevice);
        RunIssue flags = RunIssues.Find(m);
        Assert.Equal(RunIssue.SecondMouse, flags);
        Assert.True(m.TimingTrusted);
    }

    [Fact]
    public void SingleEvent_IsInsufficient_AndInvalid()
    {
        InputEvent[] events = [new InputEvent(1000, 0, 5, 5, 0, StampKind.Own, InputSource.Mouse, 0, 0, 1)];

        DeliveryStats m = DeliveryAnalysis.Run(events, Freq);

        Assert.Equal(1, m.ReportCount);
        Assert.Equal(0, m.IntervalCount);
        Assert.Equal(0.0, m.PeriodMs);
        Assert.Equal(0.0, m.PeriodRateHz);
        Assert.False(m.TimingTrusted);
        RunIssue flags = RunIssues.Find(m);
        Assert.True(flags.HasFlag(RunIssue.TooFewReports));
        Assert.True(flags.HasFlag(RunIssue.NoPeriod));
    }

    [Fact]
    public void NoEvents_ReturnsEmptyMetrics()
    {
        DeliveryStats m = DeliveryAnalysis.Run([], Freq);

        Assert.Equal(0, m.ReportCount);
        Assert.Equal(0, m.IntervalCount);
        Assert.Empty(m.ReportsPerDevice);
        Assert.Empty(m.IntervalsMs);
        Assert.False(m.TimingTrusted);
        Assert.Equal(RunIssue.TooFewReports | RunIssue.NoPeriod, RunIssues.Find(m));
        Assert.Equal(10_000, DeliveryAnalysis.Run([], Freq, captureDurationTicks: 10 * Freq).CaptureDurationMs, 6);
    }

    [Fact]
    public void IntervalsBelowTheShortestPeriod_GiveNoPeriodAndNoScore()
    {
        InputEvent[] events = Enumerable.Range(0, 100).Select(i => Current(i * Freq / 25_000)).ToArray(); // 40 µs apart

        DeliveryStats m = DeliveryAnalysis.Run(events, Freq);
        RunIssue issues = RunIssues.Find(m);

        Assert.Equal((0.0, 0.0, 0), (m.PeriodMs, m.PeriodRateHz, m.LateCount));
        Assert.True(issues.HasFlag(RunIssue.NoPeriod));
        Assert.Equal(ScoreStatus.Insufficient, Scoring.Timing(m, issues).Status);
        Assert.Equal(FindingKind.Queued, RunFinding.For(m with { MovingReportCount = 1 }, issues).Kind);
    }

    [Fact]
    public void NonIncreasingTimestamps_AreExcludedInvalid()
    {
        InputEvent[] events =
        [
            Current(100), Current(200), Current(150), Current(300),
        ];

        DeliveryStats m = DeliveryAnalysis.Run(events, Freq);

        Assert.Equal(2, m.IntervalCount);
        Assert.Equal(1, m.SkippedClockCount);
        Assert.Equal(0, m.SkippedQueuedCount);
        Assert.Equal(2, m.IntervalsMs.Count);
        Assert.Equal(0.01, m.IntervalsMs[0], 9);
        Assert.Equal(0.015, m.IntervalsMs[1], 9);
    }

    [Fact]
    public void ABatchOfAnotherMouseDoesNotCountAgainstTheOneUnderTest()
    {
        var steady = SyntheticTrace.GenerateMouse(rateHz: 1000, seconds: 1, SyntheticProfile.Steady, deviceId: 0);
        var events = steady.ToList();
        int batch = events.Max(e => e.Batch) + 1;
        InputEvent Queued(int device, int batch, int index, int size) =>
            new(events[500].Ticks + 1, device, 1, 1, 0, StampKind.Shared, InputSource.Mouse, batch, (byte)index, (byte)size);

        // Another mouse alone, then one batch that both share: twelve reports, two of them from the mouse under test.
        events.AddRange(Enumerable.Range(0, 12).Select(i => Queued(1, batch, i, 12)));
        DeliveryStats alone = DeliveryAnalysis.Run(events, Freq);
        Assert.Equal(1, alone.LargestBatch);
        Assert.True(alone.TimingTrusted);

        events.AddRange(Enumerable.Range(0, 12).Select(i => Queued(i is 3 or 9 ? 0 : 1, batch + 1, i, 12)));
        DeliveryStats shared = DeliveryAnalysis.Run(events, Freq);
        Assert.Equal(2, shared.LargestBatch);
        Assert.Equal(2, shared.BufferedReportCount);
        Assert.True(shared.TimingTrusted);
    }

    [Fact]
    public void BufferedOnly_HasNoIntervals()
    {
        var events = new List<InputEvent>();
        for (int i = 0; i < 10; i++)
        {
            events.Add(new InputEvent(1000 + (i * 1000), 0, 1, 1, 0, StampKind.Shared, InputSource.Mouse, i, 0, 2));
            events.Add(new InputEvent(1000 + (i * 1000), 0, 1, 1, 0, StampKind.Shared, InputSource.Mouse, i, 1, 2));
        }

        DeliveryStats m = DeliveryAnalysis.Run(events, Freq);

        Assert.Equal(0, m.IntervalCount);
        Assert.Equal(1.0, m.BufferedShare, 6);
        Assert.Equal(19, m.SkippedQueuedCount);
        Assert.Equal(2, m.LargestBatch);
        Assert.False(m.TimingTrusted);
    }

    [Fact]
    public void FewerThanTenIntervals_AreNotTrusted()
    {
        InputEvent[] events = Enumerable.Range(0, 11).Select(i => Current(i * 1000L)).ToArray();
        DeliveryStats nine = DeliveryAnalysis.Run(events[..10], Freq);
        DeliveryStats ten = DeliveryAnalysis.Run(events, Freq);

        Assert.Equal(9, nine.IntervalCount);
        Assert.False(nine.TimingTrusted);
        Assert.Equal(10, ten.IntervalCount);
        Assert.True(ten.TimingTrusted);
    }

    /// <summary>One batch of eight in 80,000 reports used to make a whole run doubtful. Now the share decides.</summary>
    [Fact]
    public void ARunIsTrustedWhile95PercentOfItsReportsHaveTheirOwnTime()
    {
        DeliveryStats WithQueued(int queued)
        {
            var events = SyntheticTrace.GenerateMouse(1000, 1, SyntheticProfile.Steady).ToArray();
            for (int i = 500; i < 500 + queued; i++) events[i] = events[i] with { Stamp = StampKind.Shared, Batch = 2000 };
            return DeliveryAnalysis.Run(events, Freq);
        }

        DeliveryStats most = WithQueued(50), tooMany = WithQueued(51);
        Assert.Equal((true, 50, RunIssue.None), (most.TimingTrusted, most.LargestBatch, RunIssues.Find(most)));
        Assert.Equal((false, RunIssue.ManyQueued), (tooMany.TimingTrusted, RunIssues.Find(tooMany)));
    }

    /// <summary>PulseLab hears nothing for 5 ms and then reads forty reports at once. None of them can be timed, but the silence can.</summary>
    [Fact]
    public void AStallBeforeABatchCountsAsLate()
    {
        var events = SyntheticTrace.GenerateMouse(8000, 10, SyntheticProfile.Steady).ToArray();
        long read = events[40_000].Ticks;
        for (int i = 39_961; i <= 40_000; i++) events[i] = events[i] with { Ticks = read, Stamp = StampKind.Shared, Batch = 90_000 };
        DeliveryStats m = DeliveryAnalysis.Run(events, Freq);

        Assert.Equal((40, true, 1), (m.LargestBatch, m.TimingTrusted, m.LateMovingCount));
        Assert.Equal(new LateReport(5.0, 5.0, true, Timed: false), m.LateReports[0]);
        Assert.Equal(5.0, m.LongestMs, 9);
        Assert.DoesNotContain(m.IntervalsMs, ms => ms > 0.126);
        ScoreResult score = Scoring.Timing(m, RunIssues.Find(m));
        Assert.Equal((ScoreStatus.Scored, 7.3), (score.Status, score.Score!.Value));

        // The same silence with a resting hand costs nothing.
        for (int i = 39_960; i <= 40_000; i++) events[i] = events[i] with { Dx = 0, Dy = 0 };
        DeliveryStats rest = DeliveryAnalysis.Run(events, Freq);
        Assert.Equal((0, 1), (rest.LateMovingCount, rest.LatePausedCount));
        Assert.InRange(Scoring.Timing(rest).Score!.Value, 9.9, 10);
    }

    [Fact]
    public void TargetRateMismatch_IsFlagged()
    {
        IReadOnlyList<InputEvent> events = SyntheticTrace.GenerateMouse(rateHz: 1000, seconds: 1, SyntheticProfile.Steady);
        DeliveryStats m = DeliveryAnalysis.Run(events, Freq);

        Assert.True(RunIssues.Find(m, targetRateHz: 8000).HasFlag(RunIssue.OtherRate));
        Assert.False(RunIssues.Find(m, targetRateHz: 1000).HasFlag(RunIssue.OtherRate));
        Assert.False(RunIssues.Find(m, targetRateHz: 1100).HasFlag(RunIssue.OtherRate));
    }

    [Theory]
    [InlineData(new double[] { 1, 2, 3, 4 }, 0.50, 2.5)]
    [InlineData(new double[] { 1, 2, 3, 4 }, 0.25, 1.75)]
    [InlineData(new double[] { 1, 2, 3, 4 }, 0.00, 1.0)]
    [InlineData(new double[] { 1, 2, 3, 4 }, 1.00, 4.0)]
    [InlineData(new double[] { 5 }, 0.99, 5.0)]
    public void Percentile_MatchesLinearInterpolation(double[] sorted, double p, double expected)
    {
        Assert.Equal(expected, DeliveryAnalysis.Percentile(sorted, p), 9);
    }

    [Fact]
    public void EmptyPercentile_IsZero()
    {
        Assert.Equal(0.0, DeliveryAnalysis.Percentile([], 0.5));
    }

    [Fact]
    public void InvalidArguments_AreRejected()
    {
        Assert.Throws<ArgumentNullException>(() => DeliveryAnalysis.Run(null!, Freq));
        Assert.Throws<ArgumentOutOfRangeException>(() => DeliveryAnalysis.Run([], 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => DeliveryAnalysis.Run([], -1));
    }

    private static InputEvent Current(long ticks) =>
        new(ticks, 0, 1, 1, 0, StampKind.Own, InputSource.Mouse, (int)(ticks % 1_000_000), 0, 1);
}
