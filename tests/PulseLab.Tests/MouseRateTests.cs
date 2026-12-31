using PulseLab.Core;

namespace PulseLab.Tests;

public class MouseRateTests
{
    /// <summary>
    /// A mouse that is asked at a fixed rate and has something to say only some of the times.
    /// The PC adds a delay to every report, and no report overtakes the one before.
    /// </summary>
    private static double[] Intervals(double periodMs, double sent = 1, double noiseMs = 0, Func<int, double>? delay = null, double seconds = 4, int seed = 3)
    {
        var random = new Random(seed);
        var times = new List<double>();
        for (int i = 0; i * periodMs < seconds * 1000; i++)
        {
            double noise = random.NextDouble() * noiseMs, wait = delay?.Invoke(i) ?? 0;
            if (random.NextDouble() < sent) times.Add(Math.Max((i * periodMs) + noise + wait, times.Count > 0 ? times[^1] + .002 : 0));
        }

        return [.. times.Zip(times.Skip(1), (a, b) => b - a)];
    }

    public static TheoryData<double, double> RatesAndShares()
    {
        var data = new TheoryData<double, double>();
        foreach (double hz in new[] { 125.0, 250, 500, 1000, 2000, 4000, 8000 })
            foreach (double sent in new[] { 1, .9, .7, .5, .3, .2 }) data.Add(hz, sent);
        return data;
    }

    /// <summary>A slow hand leaves out reports. The rate stays what it is.</summary>
    [Theory]
    [MemberData(nameof(RatesAndShares))]
    public void TheRateIsFoundWhenReportsAreMissing(double hz, double sent) =>
        Assert.Equal((1000 / hz, true), MouseRate.Find(Intervals(1000 / hz, sent, noiseMs: .02, seconds: 10)));

    /// <summary>Every second report comes late, so no interval is as long as the period. The most common one said 15,873 or 4,202 Hz.</summary>
    [Theory]
    [InlineData(.2)]
    [InlineData(.5)]
    [InlineData(.9)]
    public void UnevenReportsKeepTheirRate(double late)
    {
        foreach (double period in new[] { .125, .25, .5, 1 })
            Assert.Equal((period, true), MouseRate.Find(Intervals(period, delay: i => i % 2 * late * period)));
    }

    /// <summary>A wireless mouse at 4,000 Hz behind a receiver that is asked at 8,000 Hz: many reports slip by one microframe.</summary>
    [Fact]
    public void AReceiverThatIsAskedMoreOftenDoesNotRaiseTheRate()
    {
        var random = new Random(9);
        Assert.Equal((.25, true), MouseRate.Find(Intervals(.25, noiseMs: .01, delay: _ => random.NextDouble() < .3 ? .125 : 0), 8000));
        Assert.Equal((1, true), MouseRate.Find(Intervals(1, noiseMs: .01, delay: _ => random.NextDouble() < .4 ? .25 : 0), 8000));
    }

    /// <summary>The same with reports missing, so that the pace no longer tells the rate. Short gaps of half a period used to raise it.</summary>
    [Theory]
    [InlineData(.15, .03)]
    [InlineData(.3, .03)]
    [InlineData(.5, .1)]
    [InlineData(.85, .3)]
    public void AReceiverThatIsAskedMoreOftenDoesNotRaiseTheRateWhenReportsAreMissing(double slipping, double missing)
    {
        foreach (double period in new[] { .25, .5 })
            for (int seed = 1; seed <= 20; seed++)
            {
                var random = new Random(seed + 100);
                double[] intervals = Intervals(period, 1 - missing, noiseMs: .02, delay: _ => random.NextDouble() < slipping ? period / 2 : 0, seed: seed);
                Assert.Equal((period, true), MouseRate.Find(intervals, 8000));
            }
    }

    /// <summary>A mouse as fast as its receiver with a slow hand has short gaps too, and keeps its rate.</summary>
    [Theory]
    [InlineData(.45)]
    [InlineData(.3)]
    [InlineData(.2)]
    public void ASlowHandDoesNotLookLikeAReceiver(double sent)
    {
        foreach (double seconds in new[] { .5, 4 })
            for (int seed = 1; seed <= 20; seed++)
                Assert.Equal((.125, true), MouseRate.Find(Intervals(.125, sent, noiseMs: .02, seconds: seconds, seed: seed), 8000));
    }

    [Theory]
    [InlineData(7.5, null)] // Bluetooth
    [InlineData(11.25, null)]
    [InlineData(15, null)]
    [InlineData(1000 / 60.0, null)] // a remote desktop
    [InlineData(1 / 9.0, 8000)] // faster than USB
    [InlineData(.125, 1000)] // the port was read wrong
    public void WithoutAMatchTheMeasuredRateIsUsed(double period, int? port)
    {
        var (found, known) = MouseRate.Find(Intervals(period), port);
        Assert.False(known);
        Assert.Equal(period, found, 6);

        long ticks = 0;
        var events = Intervals(period).Select((ms, i) => new InputEvent(ticks += (long)Math.Round(ms * 10_000), 0, 9, 4, 0, StampKind.Own, InputSource.Mouse, i, 0, 1)).ToArray();
        DeliveryStats m = DeliveryAnalysis.Run(events, 10_000_000, portRateHz: port);
        RunIssue issues = RunIssues.Find(m);
        Assert.Equal(RunIssue.UnusualRate, issues);
        Assert.Equal(ScoreStatus.Scored, Scoring.Timing(m, issues).Status); // a hint, the numbers are as good
    }

    [Fact]
    public void AHandfulOfReportsIsOneStretch()
    {
        Assert.Equal((.125, true), MouseRate.Find([.13, .12, .125]));
        Assert.Equal((0, false), MouseRate.Find([]));
        Assert.Equal((0, false), MouseRate.Find([.04, .04, .04]));
    }
}
