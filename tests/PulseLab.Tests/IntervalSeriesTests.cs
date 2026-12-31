using PulseLab.Core;

namespace PulseLab.Tests;

public class IntervalSeriesTests
{
    [Fact]
    public void ActualElapsedTimeIncludesBufferedBreaksAndStalls()
    {
        var events = SyntheticTrace.GenerateMouse(1000, 0.006).ToArray();
        for (int i = 2; i < events.Length; i++) events[i] = events[i] with { Ticks = events[i].Ticks + 9_950_000 };
        events[3] = events[3] with { Stamp = StampKind.Shared };
        var data = new TraceData { Events = events, QpcFrequency = 10_000_000, Metadata = new() };
        var series = IntervalSeries.Build(data, data.Analyze());
        Assert.Equal(0.997, series.Fractions[1]);
        Assert.Equal(996, series.Values[1]);
        Assert.True(double.IsNaN(series.Values[2]));
        Assert.True(double.IsNaN(series.Values[3]));
        Assert.Equal(1, series.Nearest(0.9969));
        Assert.Equal(1, series.Bound(0.25));
        Assert.Equal(1, series.Bound(0.8, true));
        Assert.Equal(5, series.Bound(1, true));
    }
}
