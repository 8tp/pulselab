using PulseLab.Core;

namespace PulseLab.Tests;

public class SyntheticTraceTests
{
    [Fact]
    public void Steady_HasExactSpacingAndCount()
    {
        IReadOnlyList<InputEvent> events = SyntheticTrace.GenerateMouse(rateHz: 1000, seconds: 2, SyntheticProfile.Steady, qpcFrequency: 10_000_000);

        Assert.Equal(2000, events.Count);
        for (int i = 1; i < events.Count; i++)
        {
            Assert.Equal(10_000, events[i].Ticks - events[i - 1].Ticks);
            Assert.Equal(StampKind.Own, events[i].Stamp);
            Assert.Equal(1, events[i].BatchLength);
        }

        Assert.All(events, e =>
        {
            Assert.Equal(InputSource.Mouse, e.Source);
            Assert.True(e.Moved);
            Assert.True(e.HasOwnStamp);
        });
    }

    [Fact]
    public void Jittery_IsDeterministicForSameSeed_AndDiffersForOtherSeed()
    {
        IReadOnlyList<InputEvent> a = SyntheticTrace.GenerateMouse(1000, 1, SyntheticProfile.Jittery, seed: 5);
        IReadOnlyList<InputEvent> b = SyntheticTrace.GenerateMouse(1000, 1, SyntheticProfile.Jittery, seed: 5);
        IReadOnlyList<InputEvent> c = SyntheticTrace.GenerateMouse(1000, 1, SyntheticProfile.Jittery, seed: 6);

        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
        Assert.All(a.Zip(a.Skip(1)), pair => Assert.True(pair.Second.Ticks > pair.First.Ticks));
    }

    [Fact]
    public void Bursty_ContainsBufferedReports_WithSharedTimestamps()
    {
        IReadOnlyList<InputEvent> events = SyntheticTrace.GenerateMouse(1000, 1, SyntheticProfile.Bursty);
        var buffered = events.Where(static e => e.Stamp == StampKind.Shared).ToList();

        Assert.NotEmpty(buffered);
        Assert.All(buffered, e => Assert.False(e.HasOwnStamp));
        Assert.Contains(buffered, e => e.BatchLength == 5 && e.BatchPlace > 0);
        Assert.Equal(5, events.Max(static e => e.BatchLength));
    }

    [Fact]
    public void Dropping_SkipsThreeOfEveryHundredSlots()
    {
        IReadOnlyList<InputEvent> events = SyntheticTrace.GenerateMouse(1000, 1, SyntheticProfile.Dropping);

        Assert.Equal(970, events.Count);
        Assert.Equal(9, events.Zip(events.Skip(1)).Count(static pair => pair.Second.Ticks - pair.First.Ticks == 40_000));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(1000, 0)]
    public void InvalidArguments_AreRejected(double rate, double seconds)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SyntheticTrace.GenerateMouse(rate, seconds));
    }
}
