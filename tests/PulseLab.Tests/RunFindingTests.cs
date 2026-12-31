using PulseLab.Core;

namespace PulseLab.Tests;

public class RunFindingTests
{
    private const long Freq = 10_000_000;

    /// <summary>A steady stream in ticks of 0.1 µs. The interval before report i comes from <paramref name="interval"/>.</summary>
    private static InputEvent[] Stream(int reports, long period, Func<int, long>? interval = null, Func<int, int>? dx = null, Func<int, int>? device = null)
    {
        var events = new InputEvent[reports];
        long ticks = Freq;
        for (int i = 0; i < reports; i++)
        {
            ticks += interval?.Invoke(i) ?? period;
            events[i] = new InputEvent(ticks, device?.Invoke(i) ?? 0, dx?.Invoke(i) ?? 9, 0, 0,
                StampKind.Own, InputSource.Mouse, i, 0, 1);
        }

        return events;
    }

    private static RunFinding Find(InputEvent[] events, double? target = null, RunIssue extra = 0, int errors = 0)
    {
        DeliveryStats m = DeliveryAnalysis.Run(events, Freq, queueErrors: errors);
        return RunFinding.For(m, RunIssues.Find(m, target) | extra, target);
    }

    [Fact]
    public void SteadyRunIsClean()
    {
        Assert.Equal(new RunFinding(FindingKind.Clean), Find(Stream(8000, 1250), 8000));
        Assert.Equal(new RunFinding(FindingKind.Clean), Find(Stream(8000, 1250)));
    }

    [Theory]
    [InlineData(8000, 1250)]
    [InlineData(1000, 10_000)]
    public void FreezeWhileMovingIsNeverAPass(int rate, long period)
    {
        // Two seconds without a report. The median, the 99.9th percentile and the old checks all miss it.
        var events = Stream(rate * 10, period, i => i == rate * 5 ? 2 * Freq : period);
        var finding = Find(events, rate);
        Assert.Equal(FindingKind.Stopped, finding.Kind);
        Assert.Equal(2000, finding.Value, 6);
        Assert.False(finding.Repeat);
    }

    [Fact]
    public void RestIsNotAFreezeOrAMissingReport()
    {
        // The hand stops for two seconds: the reports on both sides carry no counts.
        var events = Stream(80_000, 1250, i => i == 40_000 ? 2 * Freq : 1250, i => i is 39_999 or 40_000 ? 0 : 9);
        var finding = Find(events, 8000);
        Assert.Equal(new RunFinding(FindingKind.Clean), finding);
    }

    [Fact]
    public void ShortLateReportsAreCounted()
    {
        var events = Stream(80_000, 1250, i => i % 16_000 == 15_999 ? 7000 : 1250);
        DeliveryStats m = DeliveryAnalysis.Run(events, Freq);
        Assert.Equal(m.LateCount, m.LateReports.Count);
        Assert.Equal(5, m.LateReports.Count);
        Assert.All(m.LateReports, late => { Assert.Equal(0.7, late.IntervalMs, 9); Assert.True(late.Moving); });
        Assert.Equal((15_998 * 1250 + 7000) / 1e7, m.LateReports[0].Seconds, 9);
        Assert.Equal(m.LateReports.Select(l => l.Seconds).Order(), m.LateReports.Select(l => l.Seconds));
        Assert.Equal(new RunFinding(FindingKind.Late, 5), Find(events, 8000));
    }

    [Fact]
    public void EveryTwentiethReportMissingIsALowRate()
    {
        var events = Stream(8000, 1250, i => i % 20 == 19 ? 2500 : 1250);
        // Exactly two periods is not late, so only the delivered rate shows the loss.
        Assert.Equal(new RunFinding(FindingKind.LowRate, 8000), Find(events, 8000));
        Assert.Equal(FindingKind.LowRate, Find(events).Kind);
    }

    [Fact]
    public void ProblemsWithTheRunComeBeforeProblemsWithTheMouse()
    {
        var frozen = Stream(8000, 1250, i => i == 4000 ? Freq : 1250);
        Assert.Equal(FindingKind.Overflow, Find(frozen, 8000, RunIssue.ReportsLost, errors: 1).Kind);
        Assert.Equal(FindingKind.ReadErrors, Find(frozen, 8000, errors: 1).Kind);
        Assert.Equal(FindingKind.Empty, Find([]).Kind);
        Assert.Equal(FindingKind.TooShort, Find(Stream(20, 1250), 8000).Kind);
        Assert.Equal(FindingKind.Still, Find(Stream(8000, 1250, dx: _ => 0), 8000).Kind);
        Assert.Equal(FindingKind.TooSlow, Find(Stream(4000, 2500, dx: _ => 1), 8000).Kind);
        Assert.Equal(new RunFinding(FindingKind.WrongRate, 4000), Find(Stream(8000, 2500), 8000));
        Assert.Equal(FindingKind.MultipleMice, Find(Stream(16_000, 625, device: i => i % 2), 8000).Kind);
        foreach (var kind in new[] { FindingKind.Overflow, FindingKind.Empty, FindingKind.TooSlow, FindingKind.WrongRate })
            Assert.True(new RunFinding(kind).Repeat);
    }

    /// <summary>A tenth of a second at full speed used to be enough for ten points.</summary>
    [Fact]
    public void AShortMovementIsNoRun()
    {
        (DeliveryStats, RunIssue, ScoreResult) Read(InputEvent[] events, double seconds)
        {
            var m = DeliveryAnalysis.Run(events, Freq, (long)(seconds * Freq));
            var issues = RunIssues.Find(m, 8000);
            return (m, issues, Scoring.Timing(m, issues, 8000));
        }

        var (tenth, issues, score) = Read(Stream(800, 1250), 10);
        Assert.Equal(99.875, tenth.MovingMs, 6);
        Assert.Equal((RunIssue.LittleMovement, ScoreStatus.Limited, 10.0), (issues, score.Status, score.Score!.Value));
        var finding = RunFinding.For(tenth, issues, 8000);
        Assert.Equal((FindingKind.Brief, true), (finding.Kind, finding.Repeat));

        // Six clean seconds and then nothing would have fewer late reports than ten seconds.
        Assert.Equal(RunIssue.LittleMovement, Read(Stream(48_000, 1250), 10).Item2);
        Assert.Equal(RunIssue.LittleMovement, Read(Stream(63_900, 1250), 10).Item2);
        Assert.Equal(RunIssue.None, Read(Stream(64_100, 1250), 10).Item2);

        // A mouse can go on reporting while it lies still. That is no movement either.
        var (still, alsoLittle, _) = Read(Stream(80_000, 1250, dx: i => i < 32_000 ? 20 : 0), 10);
        Assert.Equal(31_999 * .125 + 50, still.MovingMs, .2);
        Assert.Equal(RunIssue.LittleMovement, alsoLittle);

        // Reports without a movement now and then belong to a moving hand.
        Assert.Equal(RunIssue.None, Read(Stream(80_000, 1250, dx: i => i % 3 == 0 ? 9 : 0), 10).Item2);
    }

    /// <summary>A stop while the mouse moves is not a rest, so it takes nothing away from the time it moved.</summary>
    [Fact]
    public void AStopCountsAsMovingAndAPauseDoesNot()
    {
        double Moving(Func<int, int> dx) => DeliveryAnalysis.Run(Stream(80_000, 1250, i => i == 40_000 ? 2 * Freq : 1250, dx), Freq).MovingMs;
        Assert.Equal(79_998 * .125 + 2000, Moving(_ => 9), 3);
        Assert.Equal(79_998 * .125, Moving(i => i is 39_999 or 40_000 ? 0 : 9), 3);
    }

    [Fact]
    public void WithoutADeclaredRateThePortGivesAHint()
    {
        var m = DeliveryAnalysis.Run(Stream(1000, 10_000), Freq);
        Assert.Equal(RunIssue.BelowPortRate, RunIssues.Find(m, portRateHz: 8000));
        Assert.Equal(RunIssue.None, RunIssues.Find(m, portRateHz: 1000));
        Assert.Equal(RunIssue.None, RunIssues.Find(m, portRateHz: 1300)); // within 25 %
        Assert.Equal(RunIssue.None, RunIssues.Find(m));
        Assert.Equal(RunIssue.None, RunIssues.Find(m, targetRateHz: 1000, portRateHz: 8000)); // said to be so
        Assert.Equal(RunIssue.OtherRate, RunIssues.Find(m, targetRateHz: 8000, portRateHz: 8000));

        // It is a hint. The score and the comparison with other runs stay as they are.
        Assert.Equal(ScoreStatus.Scored, Scoring.Timing(m, RunIssue.BelowPortRate).Status);
        var run = RunStore.Summarize("a.plab", new TraceData
        {
            Metadata = new() { DeviceName = "Mouse A", PortRateHz = 8000 }, QpcFrequency = Freq, Events = Stream(1000, 10_000),
        });
        Assert.Equal(RunIssue.BelowPortRate, run.Flags);
        Assert.Null(RunStore.Eligibility(run));
    }

    [Fact]
    public void ASlowHandIsNoticedOnAutoToo()
    {
        var slow = DeliveryAnalysis.Run(Stream(8000, 1250, dx: i => i % 2), Freq);
        Assert.Equal(RunIssue.SlowHand, RunIssues.Find(slow));
        Assert.Equal(RunIssue.None, RunIssues.Find(DeliveryAnalysis.Run(Stream(8000, 1250, dx: _ => 1), Freq)));
        Assert.Equal(RunIssue.None, RunIssues.Find(DeliveryAnalysis.Run(Stream(1250, 80_000, dx: i => i % 2), Freq))); // 125 Hz
    }

    [Fact]
    public void TheReportRateCountsIntervals()
    {
        var m = DeliveryAnalysis.Run(Stream(11, 1_000_000), Freq); // eleven reports in one second
        Assert.Equal((10.0, 10.0), (m.ReportRateHz, m.PeriodRateHz));
    }

    [Fact]
    public void QueuedReportsAreNamed()
    {
        var events = SyntheticTrace.GenerateMouse(1000, 10, SyntheticProfile.Bursty).ToArray();
        Assert.Equal(FindingKind.Queued, Find(events, 1000).Kind);
    }
}
