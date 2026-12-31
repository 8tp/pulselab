using PulseLab.Core;

namespace PulseLab.Tests;

/// <summary>Fixed examples for every score. A changed value needs a new version, see docs/scoring.md.</summary>
public class ScoringTests
{
    private const long Freq = SyntheticTrace.DefaultQpcFrequency;

    [Theory]
    [InlineData(1000, SyntheticProfile.Steady, 10)]
    [InlineData(1000, SyntheticProfile.Jittery, 9.7)]
    [InlineData(1000, SyntheticProfile.Dropping, 5.2)]
    [InlineData(1000, SyntheticProfile.Bursty, 2)]
    [InlineData(8000, SyntheticProfile.Steady, 10)]
    [InlineData(8000, SyntheticProfile.Jittery, 9.7)]
    [InlineData(8000, SyntheticProfile.Dropping, 6.4)]
    [InlineData(8000, SyntheticProfile.Bursty, 3.5)]
    public void TimingExamples(int hz, SyntheticProfile profile, double expected)
    {
        var m = DeliveryAnalysis.Run(SyntheticTrace.GenerateMouse(hz, 2, profile, seed: 12345), Freq);
        var score = Scoring.Timing(m, RunIssues.Find(m, hz), hz);
        Assert.Equal(expected, score.Score);
        Assert.Equal(profile == SyntheticProfile.Bursty ? ScoreStatus.Limited : ScoreStatus.Scored, score.Status);
        Assert.Equal(score.Score!.Value, Math.Clamp(score.Parts.Sum(p => p.Points), 0, 10), .05);
        Assert.Equal(score.Score, Scoring.Timing(m).Score);
    }

    /// <summary>A mouse set to 8,000 Hz that sends 1,000 loses most points. Without a declared rate it is judged by its own.</summary>
    [Fact]
    public void ASteadyMouseIsJudgedByTheRateItWasSetTo()
    {
        var m = DeliveryAnalysis.Run(SyntheticTrace.GenerateMouse(1000, 2, SyntheticProfile.Steady), Freq);
        Assert.Equal(1.3, Scoring.Timing(m, targetRateHz: 8000).Score);
        Assert.Equal(10, Scoring.Timing(m).Score);
        Assert.Equal(10, Scoring.Timing(m, targetRateHz: 500).Score);
    }

    /// <summary>Ten points are for a run without any late report. The first one costs a tenth if it is only just late.</summary>
    [Theory]
    [InlineData(0, 10)]
    [InlineData(1, 9.9)]
    [InlineData(5, 9.8)]
    [InlineData(30, 9.4)]
    public void AFewReportsThatAreJustLateCostLittle(int late, double expected)
    {
        long ticks = Freq;
        var events = Enumerable.Range(0, 80_000).Select(i =>
            new InputEvent(ticks += i % 2500 == 1250 && i / 2500 < late ? 2520 : 1250, 0, 9, 4, 0, StampKind.Own, InputSource.Mouse, i, 0, 1)).ToArray();
        var m = DeliveryAnalysis.Run(events, Freq);
        Assert.Equal(late, m.LateMovingCount);
        Assert.Equal(expected, Scoring.Timing(m).Score);
    }

    /// <summary>Ten seconds without a fault but for one stop.</summary>
    [Theory]
    [InlineData(1, 9.1)]
    [InlineData(10, 6.4)]
    [InlineData(100, 3.1)]
    [InlineData(500, .2)]
    [InlineData(2000, 0)]
    public void OneLongStopCostsMostPoints(double ms, double expected)
    {
        long ticks = Freq;
        var events = Enumerable.Range(0, 80_000 - (int)(ms * 8)).Select(i =>
            new InputEvent(ticks += i == 40_000 ? (long)(ms * 10_000) : 1250, 0, 9, 4, 0, StampKind.Own, InputSource.Mouse, i, 0, 1)).ToArray();
        Assert.Equal(expected, Scoring.Timing(DeliveryAnalysis.Run(events, Freq), targetRateHz: 8000).Score);
    }

    /// <summary>Reports just below the late limit. The middle half of the intervals is perfect in the first two cases, but the average is not.</summary>
    [Theory]
    [InlineData(10, .9, 9.3)]
    [InlineData(5, .9, 8.6)]
    [InlineData(2, .2, 9.2)]
    [InlineData(2, .5, 8)]
    [InlineData(2, .9, 8)]
    public void ReportsThatAreAlmostLateCostPoints(int every, double periods, double expected)
    {
        var events = Enumerable.Range(0, 80_000).Select(i =>
            new InputEvent(Freq + (i * 1250) + (i % every == every - 1 ? (long)(periods * 1250) : 0), 0, 9, 4, 0, StampKind.Own, InputSource.Mouse, i, 0, 1)).ToArray();
        var m = DeliveryAnalysis.Run(events, Freq);
        Assert.Equal((8000.0, 0), (m.PeriodRateHz, m.LateCount));
        Assert.Equal(2 * periods / every, m.TimingError, 3);
        Assert.Equal(expected, Scoring.Timing(m).Score);
    }

    [Fact]
    public void ReadErrorsMakeAScoreLimitedButDoNotChangeIt()
    {
        var events = SyntheticTrace.GenerateMouse(1000, 2, SyntheticProfile.Steady);
        foreach (var m in new[] { DeliveryAnalysis.Run(events, Freq, queueErrors: 1), DeliveryAnalysis.Run(events, Freq, damagedReports: 1) })
        {
            var score = Scoring.Timing(m, RunIssues.Find(m));
            Assert.Equal((ScoreStatus.Limited, 10), (score.Status, score.Score));
        }
    }

    /// <summary>More, later and more uneven must never raise the score.</summary>
    [Fact]
    public void WorseRunsNeverScoreHigher()
    {
        double Run(int late, double lateMs, int jitterTicks)
        {
            var random = new Random(5);
            long ticks = Freq;
            var events = new InputEvent[16_000];
            for (int i = 0; i < events.Length; i++)
            {
                ticks += late > 0 && i > 0 && i % (events.Length / (late + 1)) == 0 ? (long)(lateMs * Freq / 1000) : 1250;
                events[i] = new(ticks + random.Next(-jitterTicks, jitterTicks + 1), 0, 9, 4, 0, StampKind.Own, InputSource.Mouse, i, 0, 1);
            }
            return Scoring.Timing(DeliveryAnalysis.Run(events, Freq), targetRateHz: 8000).Score!.Value;
        }

        double[] more = [Run(0, 0, 0), Run(1, .5, 0), Run(3, .5, 0), Run(10, .5, 0), Run(40, .5, 0), Run(200, .5, 0)];
        double[] later = [Run(3, .4, 0), Run(3, 2, 0), Run(3, 6, 0), Run(3, 20, 0)];
        double[] uneven = [Run(0, 0, 0), Run(0, 0, 150), Run(0, 0, 300), Run(0, 0, 500)];
        foreach (var series in new[] { more, later, uneven })
        {
            Assert.Equal(series.OrderDescending(), series);
            Assert.True(series[0] - series[^1] >= .8, string.Join(" ", series));
        }
        Assert.Equal(10, more[0]);
        Assert.True(more[1] < 10);
    }

    [Theory]
    [InlineData(150, 0, 10)]
    [InlineData(120, 0, 10)]
    [InlineData(171, 0, 8.8)]
    [InlineData(200, 0, 7.5)]
    [InlineData(200, 1, 7)]
    [InlineData(300, 0, 5)]
    [InlineData(300, 30, 0)]
    public void ReactionExamples(int ms, int falseStarts, double expected)
    {
        var score = Session(ms, 5, falseStarts).Score;
        Assert.Equal(expected, score.Score);
        Assert.Equal(ScoreStatus.Scored, score.Status);
    }

    [Fact]
    public void FourTrialsAreTooFewAndExportsCarryTheScore()
    {
        Assert.Null(Session(180, 4).Score.Score);
        var session = Session(200, 5);
        Assert.Contains("\"Version\": \"pulselab-reaction-2\"", session.ToJson());
        Assert.Equal(7.5, ReactionSession.Parse(session.ToJson()).Score.Score);
        Assert.EndsWith(",\"\",7.5,Refresh,0\r\n", session.ToCsv());
    }

    [Fact]
    public void ButtonExamples()
    {
        Assert.Null(Clicks(new(), 30).Score);
        Assert.Equal(10, Clicks(new(LabMode.Clicks), 30).Score!.Score);
        Assert.Equal(8, Clicks(new(LabMode.Clicks), 24).Score!.Score);
        Assert.Equal(9, Clicks(new(LabMode.Clicks), 30, bounces: 1).Score!.Score);
        Assert.Equal(0, Clicks(new(LabMode.Clicks), 30, bounces: 12).Score!.Score);
        Assert.Null(Clicks(new(LabMode.Clicks), 0).Score!.Score);
        Assert.Null((Clicks(new(LabMode.Clicks), 30) with { DamagedReports = 1 }).Score!.Score);
        Assert.Equal(10, Wheel(120, 120, 120, 120, 120, 120, 120, 120, 120, 120).Score!.Score);
        Assert.Equal(9, Wheel(120, 120, 120, 120, 120, 120, 120, 120, 120).Score!.Score);
        Assert.Equal(8.5, Wheel(120, 120, 120, 120, 120, -120, -60, 120, 120, 120, 120, 120).Score!.Score);
    }

    /// <summary>A bounce inside a hold is one fault, not two.</summary>
    [Fact]
    public void AnInterruptedHoldCostsOnePoint()
    {
        var recorder = new LabRecorder(0, 1000, 0);
        long t = 100;
        for (int i = 0; i < 5; i++, t += 3000)
        {
            Press(recorder, t, 2100);
            if (i == 2) Press(recorder, t + 2105, 40);
        }
        var r = recorder.Snapshot(20_000, new(LabMode.Holds));
        Assert.Equal(1, r.Buttons[0].Candidates);
        Assert.Equal(1, r.Buttons[0].PossibleInterruptions);
        Assert.Equal(9, r.Score!.Score);
    }

    internal static IEnumerable<ScoreResult> Examples()
    {
        var m = DeliveryAnalysis.Run(SyntheticTrace.GenerateMouse(8000, 1, SyntheticProfile.Bursty), Freq);
        return [Scoring.Timing(m), Scoring.Timing(DeliveryAnalysis.Run([], Freq)), Session(200, 5, 2).Score, Session(200, 1).Score,
            Clicks(new(LabMode.Clicks), 30, 2).Score!, Clicks(new(LabMode.Clicks), 0).Score!, Wheel(120, -120).Score!];
    }

    private static ReactionSession Session(int ms, int trials, int falseStarts = 0) => new(new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero),
        new(Trials: trials), new("Monitor", "DISPLAY1", 1920, 1080, 240), "D3D11", "Exclusive", "Windows", 1000,
        [.. Enumerable.Range(0, trials).Select(i => new ReactionTrial(i * 5000, 2000, i * 5000 + 2000, i * 5000 + 2000, i * 5000 + 2000 + ms, i == 0 ? falseStarts : 0))]);

    private static LabResult Clicks(LabPlan plan, int count, int bounces = 0)
    {
        var recorder = new LabRecorder(0, 1000, 0);
        // A bounce splits a click in two, so the count of completed clicks stays the same.
        for (int i = 0, n = 0; n < count; i++)
        {
            Press(recorder, 100 + i * 400, 60);
            n++;
            if (i < bounces && n < count) { Press(recorder, 100 + i * 400 + 65, 30); n++; }
        }
        return recorder.Snapshot(35_000, plan);
    }

    private static LabResult Wheel(params short[] deltas)
    {
        var recorder = new LabRecorder(0, 1000, 0);
        for (int i = 0; i < deltas.Length; i++) recorder.Add(Event(100 + i * 50, InputEvent.Wheel, deltas[i]));
        return recorder.Snapshot(10_000, new(LabMode.Slow));
    }

    private static void Press(LabRecorder recorder, long at, int ms)
    {
        recorder.Add(Event(at, InputEvent.LeftDown));
        recorder.Add(Event(at + ms, InputEvent.LeftUp));
    }

    private static InputEvent Event(long at, ushort flags, short delta = 0) =>
        new(at, 0, 0, 0, flags, StampKind.Own, InputSource.Mouse, (int)at, 0, 1, delta);
}
