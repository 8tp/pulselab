using PulseLab.Core;

namespace PulseLab.Tests;

public class LateReportTests
{
    private const long Freq = 10_000_000;

    // 1,000 intervals at 8 kHz. Four take 0.3125 ms, three of them between reports without movement.
    private static InputEvent[] WithPauses()
    {
        var events = new InputEvent[1001];
        long ticks = Freq;
        for (int i = 0; i < events.Length; i++)
        {
            ticks += i is 200 or 400 or 600 or 800 ? 3125 : 1250;
            bool idle = i is 199 or 200 or 399 or 400 or 599 or 600;
            events[i] = new InputEvent(ticks, 0, 0, idle ? 0 : -7, idle ? InputEvent.Wheel : (ushort)0,
                StampKind.Own, InputSource.Mouse, i, 0, 1);
        }

        return events;
    }

    [Fact]
    public void PausesAreCountedApartAndCostNoPoints()
    {
        DeliveryStats m = DeliveryAnalysis.Run(WithPauses(), Freq);
        Assert.Equal(1000, m.IntervalCount);
        Assert.Equal(4, m.LateCount);
        Assert.Equal(3, m.LatePausedCount);
        Assert.Equal(1, m.LateMovingCount);
        Assert.Equal(0.3125, m.LongestMs);
        Assert.Equal(4, m.IntervalsMs.Count(dt => dt > 2 * m.PeriodMs));
        Assert.Equal(RunIssue.None, RunIssues.Find(m, 8000));

        // 997 counted intervals in 124.8125 ms, where 998.5 were due.
        ScoreResult score = Scoring.Timing(m, targetRateHz: 8000);
        Assert.Equal(["Reports delivered", "Late reports", "Longest late", "Timing error", "Buffered"], score.Parts.Select(p => p.Name));
        Assert.Equal(9970 / 998.5, score.Parts[0].Points, 9);
        Assert.Equal(-4 * Math.Sqrt(.001 / .02), score.Parts[1].Points, 9);
        Assert.Equal(-10 * Math.Log10(1.0625) / 3, score.Parts[2].Points, 9);
        Assert.Equal(1.5 / 997, m.TimingError, 9); // 0.3125 ms are 1.5 periods too long. The pauses are left out.
        Assert.Equal(-2 * 1.5 / 997 / .5, score.Parts[3].Points, 9);
        Assert.Equal(9, score.Score);
    }

    [Fact]
    public void DoubtfulPausesStillCountAsLate()
    {
        InputEvent[] events = WithPauses();
        // Three counts in the 0.5 ms before the late report gives exactly 6,000 counts/s.
        events[797] = events[797] with { Ticks = events[797].Ticks - 2500 };
        events[798] = events[798] with { Ticks = events[798].Ticks - 1250, Dy = 2 };
        events[799] = events[799] with { Dy = 1 };
        events[800] = events[800] with { Dy = 1 };
        events[801] = events[801] with { Dy = 0 };
        events[802] = events[802] with { Dy = 1 };
        Assert.Equal(1, DeliveryAnalysis.Run(events[797..], Freq).LateMovingCount);
        events[798] = events[798] with { Dy = 1 };
        Assert.Equal(1, DeliveryAnalysis.Run(events[797..], Freq).LatePausedCount);
    }

    /// <summary>A hand that starts slowly gives the mouse nothing to send. One long interval at the start cost most of the score.</summary>
    [Fact]
    public void WhereARecordingBeginsOrEndsTheKnownSideDecides()
    {
        InputEvent[] events = WithPauses();
        foreach (int i in new[] { 797, 798, 799, 800, 801, 802 }) events[i] = events[i] with { Dy = i == 800 ? 1 : 0 };
        int Moving(Range range) => DeliveryAnalysis.Run(events[range], Freq).LateMovingCount;
        Assert.Equal([0, 0, 0], [Moving(799..), Moving(798..), Moving(797..)]);
        Assert.Equal([0, 0, 0], [Moving(650..801), Moving(650..802), Moving(650..803)]);

        // A fast hand on the known side, or a report from the queue, still counts as late.
        events[798] = events[798] with { Stamp = StampKind.Shared };
        Assert.Equal(1, Moving(797..));
        events[801] = events[801] with { Dy = 7 };
        Assert.Equal([1, 1], [Moving(799..), Moving(650..802)]);
    }

    [Fact]
    public void NextToAReportFromTheQueueOnlyTheTimeWithoutReportsCounts()
    {
        InputEvent[] events = WithPauses();
        events[200] = events[200] with { Stamp = StampKind.Shared };
        events[799] = events[799] with { Stamp = StampKind.Shared };
        DeliveryStats m = DeliveryAnalysis.Run(events, Freq);
        Assert.Equal(4, m.SkippedQueuedCount);
        Assert.Equal(996, m.IntervalCount);
        Assert.Equal([(.3125, false, false), (.3125, false, true), (.3125, false, true), (.3125, true, false)],
            m.LateReports.Select(l => (l.IntervalMs, l.Moving, l.Timed)));
        Assert.Equal((3, 1), (m.LatePausedCount, m.LateMovingCount));

        // Two pauses were timed: 994 counted intervals in 124.25 ms, all that were due.
        Assert.Equal(10, Scoring.Timing(m, targetRateHz: 8000).Parts[0].Points, 9);
    }

    [Fact]
    public void MovingJitterCountsEvenOneTickOverTwoSlots_AndExactBoundaryDoesNot()
    {
        InputEvent[] events = WithPauses();
        // The next interval compensates. The short intervals still count as early.
        events[50] = events[50] with { Ticks = events[50].Ticks + 1250 };
        events[51] = events[51] with { Ticks = events[51].Ticks + 400 };
        events[70] = events[70] with { Ticks = events[70].Ticks + 1251 };
        events[71] = events[71] with { Ticks = events[71].Ticks + 400 };
        DeliveryStats m = DeliveryAnalysis.Run(events, Freq);
        Assert.Equal(5, m.LateCount);
        Assert.Equal(2, m.LateMovingCount);
        Assert.Equal(2, m.EarlyCount);
        Assert.Equal(0.002, m.EarlyShare);
    }

    [Theory]
    [InlineData(0, 0, 1, 0, 1)] // Both sides 4,000 counts/s, sparse at 8 kHz.
    [InlineData(1, 0, 1, 0, 0)] // Fast before.
    [InlineData(0, 1, 1, 0, 0)] // Fast after.
    [InlineData(0, 0, 2, 0, 0)] // More than one count in the late report.
    [InlineData(0, 0, 1, 1, 0)] // A buffered flank cannot establish a pause.
    [InlineData(0, 0, 1, 2, 0)] // Nor can a non-monotonic flank.
    public void SparseMotionNeedsTwoUninterruptedSlowFlanks(int before, int after, int end, int interruption, int excluded)
    {
        InputEvent[] events = WithPauses();
        events[798] = events[798] with { Dy = -before };
        events[799] = events[799] with { Dy = -1 };
        events[800] = events[800] with { Dy = end };
        events[801] = events[801] with { Dy = after };
        events[802] = events[802] with { Dy = 1 };
        if (interruption == 1)
        {
            events[798] = events[798] with { Stamp = StampKind.Shared };
        }
        else if (interruption == 2)
        {
            events[802] = events[802] with { Ticks = events[801].Ticks };
        }

        // Another device interleaving a large delta must never enter the motion window.
        var stream = events.ToList();
        stream.Insert(800, events[799] with { DeviceId = 2, Dx = int.MinValue });
        DeliveryStats m = DeliveryAnalysis.Run(stream, Freq);
        Assert.Equal(4, m.LateCount);
        Assert.Equal(3 + excluded, m.LatePausedCount);
        Assert.Equal(1 - excluded, m.LateMovingCount);
    }

    [Fact]
    public void AMouseAtRestIsLimitedOrNotScored()
    {
        InputEvent[] idle = WithPauses().Select(e => e with { Dx = 0, Dy = 0 }).ToArray();
        DeliveryStats m = DeliveryAnalysis.Run(idle, Freq);
        RunIssue flags = RunIssues.Find(m, 8000);
        Assert.Equal(RunIssue.SlowHand | RunIssue.LittleMovement, flags);
        Assert.Equal(0, m.LateMovingCount);
        Assert.Equal(4, m.LatePausedCount);
        Assert.Equal(ScoreStatus.Limited, Scoring.Timing(m, flags, 8000).Status);

        DeliveryStats shortRun = DeliveryAnalysis.Run(idle[190..222], Freq);
        ScoreResult score = Scoring.Timing(shortRun, RunIssues.Find(shortRun, 8000), 8000);
        Assert.Equal(ScoreStatus.Insufficient, score.Status);
        Assert.Null(score.Score);
        Assert.Empty(score.Parts);
    }

    [Fact]
    public void RunsSavedWithAnOlderFormulaAreScoredAgainAndStayComparable()
    {
        RunSummary Replay(string? version)
        {
            using var stream = new MemoryStream();
            TraceFile.Write(stream, new TraceMetadata { DeviceName = "Mouse", ScoreVersion = version }, Freq, WithPauses());
            stream.Position = 0;
            return RunStore.Summarize(version + ".plab", TraceFile.Read(stream));
        }

        RunSummary[] runs = [Replay(Scoring.TimingVersion), Replay("an-older-formula"), Replay(null)];
        Assert.All(runs, run => Assert.Equal(runs[0].Score.Score, run.Score.Score));
        Assert.All(runs, run => Assert.Equal(Scoring.TimingVersion, run.Score.Version));
        MatchingRuns matching = RunStore.Matching(runs[0], runs);
        Assert.Equal(3, matching.Comparable.Count);
        Assert.Empty(matching.Excluded);
    }
}
