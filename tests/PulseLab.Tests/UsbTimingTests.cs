using PulseLab.Core;
using static PulseLab.Core.UsbTimingReport;

namespace PulseLab.Tests;

public class UsbTimingTests
{
    [Fact]
    public void AcceptsOnlyKnownBulkOrInterruptCompletionAndMouseDescriptors()
    {
        Assert.True(IsCompletion(Ucx, 27, 0, 2));
        Assert.True(IsCompletion(Ucx, 27, 1, 2));
        Assert.True(IsCompletion(UsbPort, 70, 0, 26));
        Assert.True(IsCompletion(UsbPort, 71, 0, 27));
        Assert.False(IsCompletion(Ucx, 27, 2, 2));
        Assert.False(IsCompletion(Ucx, 27, 0, 1));
        Assert.False(IsCompletion(UsbPort, 71, 0, 26));
        Assert.False(IsCompletion(Win32k, 27, 0, 2));
        Assert.True(IsMouseApc(Win32k, 234, 0, 0));
        Assert.False(IsMouseApc(Win32k, 235, 0, 0));
        Assert.False(IsMouseApc(Win32k, 234, 1, 0));
    }

    [Fact]
    public void AlignedLanesClipStartupAndShutdownPreservingCoincidentEvents()
    {
        long[] lane = Align([99, 102, 100, 104, 103, 101, 101], 100, 4);
        Assert.Equal(new long[] { 0, 1, 1, 2, 3 }, lane);
        Assert.Equal(new[] { 3, 2 }, Histogram(lane, 4, 2));
        Assert.Equal(new[] { 0, 0 }, Histogram([], 4, 2));
        Assert.Equal(new[] { 1, 1 }, Histogram([-1, 0, 3, 4], 4, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => Histogram([], 0, 2));
    }

    [Fact]
    public void LateReportsLieOnTheClockOfTheRecording()
    {
        // 1,000 reports a second from tick 5,000,000. The 301st comes 4 ms late, the 501st is stuck behind another one in the queue,
        // and the 701st comes out of the queue after 4 ms without any.
        long T(int i) => 5_000_000 + 20_000 + i * 10_000L + (i >= 300 ? 40_000 : 0) + (i >= 700 ? 40_000 : 0);
        var events = Enumerable.Range(0, 900).Select(i =>
            new InputEvent(T(i), 3, 12, 5, 0, i is 500 or 700 ? StampKind.Shared : StampKind.Own, InputSource.Mouse, i, 0, 1)).ToArray();
        long[] late = FindLate(events, 10_000_000, 5_000_000, 10_000_000);
        Assert.Equal([20_000 + 3_040_000L], late);
        Assert.Equal([], FindLate([], 10_000_000, 5_000_000, 10_000_000));

        var report = new UsbTimingReport(10_000_000, 10_000_000, [], [], Align(events.Where(e => e.HasOwnStamp).Select(e => e.Ticks), 5_000_000, 10_000_000),
            1, 0, 0, 0, false, 0, 0, 0, 0, 0, 3, [], [], late);
        Assert.Equal(20_000 + 2_990_000, report.Before(late[0]));
        Assert.Equal(0, report.Before(20_000));
        Assert.Contains("\"LateTicks\":[3060000]", System.Text.Json.JsonSerializer.Serialize(report));
    }

    [Fact]
    public void ZoomedRowsCountOnlyWhatIsInView()
    {
        Assert.Equal(new[] { 1, 2 }, Histogram([9, 10, 12, 13, 14], 10, 4, 2));
        Assert.Equal(new[] { 0, 0 }, Histogram([9, 14], 10, 4, 2));
    }

    [Fact]
    public void CountsCoincidentWindowsWithoutMatchingIndividualReports()
    {
        Assert.Equal(new MotionOverlap(200, 2, 1, 1, 1),
            MotionOverlap.Calculate(2000, [1, 2, 9, 10, 2000], [10, 11, 20], [0, 21]));
        var report = new UsbTimingReport(1000, 2000, [1, 19], [], [1, 10], 1, 0, 0, 0, false,
            0, 0, 0, 2, 0, 0, [], [1, 10]);
        Assert.Equal(0, report.Motion!.WithMotionAndUsb);
        Assert.Equal(2, (report with { DeviceInterruptTicks = null }).Motion!.WithMotionAndUsb);
    }
}
