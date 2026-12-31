using PulseLab.Core;
using static PulseLab.Core.InputEvent;

namespace PulseLab.Tests;

public class ButtonLabTests
{
    private static InputEvent E(long t, ushort flags, short delta = 0, int id = 4, uint raw = 0) =>
        new(t, id, 0, 0, flags, StampKind.Own, InputSource.Mouse, (int)t, 0, 1, delta, raw);

    private static LabResult Run(params InputEvent[] events)
    {
        var recorder = new LabRecorder(4, 1000, 0);
        foreach (var e in events) recorder.Add(e);
        return recorder.Snapshot(10_000, new(LabMode.Holds));
    }

    [Fact]
    public void RecordedClockAndDeviceControlPairingIncludingExactThreshold()
    {
        var r = Run(E(0, LeftDown), E(3, LeftUp, id: 1), E(2000, LeftUp), E(2014, LeftDown),
            E(2200, LeftUp), E(2215, LeftDown), E(2220, LeftUp), E(2500, LeftDown));
        var b = r.Buttons[0];
        Assert.Equal(4, b.Presses);
        Assert.Equal(1, b.LongHolds);
        Assert.Equal(2, b.PossibleInterruptions);
        Assert.Equal(1, b.Candidates);
        Assert.True(b.Incomplete);
        Assert.Equal(2000, r.Transitions[1].HoldMs);
        Assert.Equal(14, r.Transitions[2].ReleaseToPressMs);
        Assert.Equal(15, r.Transitions[4].ReleaseToPressMs);
        Assert.Equal(1, b.DoublePairs);
    }

    [Fact]
    public void BufferedReleaseAndSharedClockOnEitherSideNeverSupplyTiming()
    {
        var r = Run(E(1, LeftDown), E(2, LeftUp) with { Stamp = StampKind.Shared },
            E(3, LeftDown), E(3, 0), E(4, LeftUp), E(4, LeftDown), E(5, LeftUp) with { BatchLength = 2 });
        Assert.Equal(3, r.Buttons[0].Completed);
        Assert.Equal(5, r.UnknownTiming);
        Assert.Equal(0, r.Buttons[0].Candidates);
        Assert.All(r.Transitions, t => { Assert.Null(t.HoldMs); Assert.Null(t.ReleaseToPressMs); });
    }

    [Fact]
    public void ChordsConflictsAndRawStateAreOrderedWithoutInventedEdges()
    {
        var r = Run(E(1, RightDown | MiddleDown | Button4Down | Button5Down, raw: 0x100),
            E(2, 0, raw: 0x100), E(3, 0), E(4, Button4Down), E(5, Button5Up),
            E(6, MiddleUp | MiddleDown), E(7, LeftUp));
        Assert.Equal(6, r.Reports.Count);
        Assert.True(r.Reports[0].Simultaneous);
        Assert.Equal(30, r.Reports[0].HeldMask);
        Assert.Equal(0x100u, r.Reports[0].RawButtons);
        Assert.Equal(0u, r.Reports[1].RawButtons);
        Assert.Equal(ButtonEdge.DuplicateDown, r.Transitions[4].Edge);
        Assert.Equal(ButtonEdge.Conflicting, r.Transitions[6].Edge);
        Assert.Equal(ButtonEdge.OrphanUp, r.Transitions[7].Edge);
        Assert.Equal(0, r.Buttons[2].Completed);
        Assert.True(r.Buttons[1].Incomplete);
    }

    [Fact]
    public void GuidedWheelPreservesSignsFractionsZerosAndAxesIncludingSilence()
    {
        var rec = new LabRecorder(4, 1000, 500, 5500);
        var plan = new LabPlan(LabMode.Fast, Direction: -1);
        rec.Add(E(499, Wheel, 120));
        rec.Add(E(5500, Wheel, 120));
        Assert.Equal(0, rec.Snapshot(9999, plan).Progress);
        Assert.True(rec.Snapshot(9999, plan).NoTravel);
        rec.Add(E(500, Wheel, -30));
        rec.Add(E(520, HorizontalWheel, short.MinValue));
        rec.Add(E(530, Wheel, 0));
        rec.Add(E(535, Wheel, 15) with { Stamp = StampKind.Shared });
        rec.Add(E(550, Wheel, -120));
        rec.Add(E(555, Wheel | HorizontalWheel, 120));
        var r = rec.Snapshot(9999, plan);
        Assert.True(r.BelowGoal);
        Assert.False(r.NoTravel);
        Assert.Equal([3, 0, 0, 0, 0], r.Vertical.TimedReportsBySecond);
        Assert.Equal(1.25, r.Progress);
        Assert.Equal(1.375, r.Vertical.TravelSteps);
        Assert.Equal(-1.125, r.Vertical.NetSteps);
        Assert.Equal(2, r.Vertical.Reversals);
        Assert.Equal(1, r.Vertical.Opposite);
        Assert.Equal(1, r.Vertical.ZeroDeltas);
        Assert.Equal(.8, r.Vertical.ReportsPerSecond);
        Assert.Equal(30, r.Vertical.LongestGapMs);
        Assert.Null(r.Vertical.Points[^1].IntervalMs);
        Assert.Equal(32768 / 120.0, r.Horizontal.TravelSteps);
        Assert.Equal(1, r.AmbiguousWheelReports);
    }

    [Fact]
    public void ReplayPreservesQueueOrderBatchAndSourceWithoutChangingTrace()
    {
        InputEvent[] events = [E(100, MiddleDown), E(110, MiddleUp) with
            { Stamp = StampKind.Shared, BatchLength = 3, BatchPlace = 1 },
            E(110, Wheel, -1) with { Stamp = StampKind.Shared, BatchLength = 3, BatchPlace = 2 },
            E(111, MiddleDown) with { Source = (InputSource)9 }, E(112, MiddleDown, id: 2), E(113, MiddleDown)];
        using var stream = new MemoryStream();
        TraceFile.Write(stream, new TraceMetadata { DeviceId = 4 }, 1000, events, captureDurationTicks: 500, queueErrors: 1);
        stream.Position = 0;
        var trace = TraceFile.Read(stream);
        var r = ButtonLab.Replay(trace, 4);
        Assert.Equal(4, r.Reports.Count);
        Assert.Equal(1, r.QueueErrors);
        Assert.Equal(2, r.UnknownTiming);
        Assert.Equal(3, r.Reports[1].BatchLength);
        Assert.Equal(2, r.Reports[2].BatchPlace);
        Assert.Equal(-1 / 120.0, r.Vertical.NetSteps);
        Assert.Equal(2, r.Vertical.ReportsPerSecond);
        Assert.Null(r.Transitions[^1].ReleaseToPressMs);
        Assert.Equal(events, trace.Events);
    }

    [Fact]
    public void GuidedPairsNeverOverlapAndOtherButtonsDoNotAdvanceTarget()
    {
        var rec = new LabRecorder(4, 1000, 0);
        foreach (var e in new[] { E(1, Button5Down | LeftDown), E(5, Button5Up | LeftUp),
            E(505, Button5Down), E(510, Button5Up), E(520, Button5Down), E(530, Button5Up),
            E(1031, Button5Down), E(1040, Button5Up) }) rec.Add(e);
        Assert.Equal(1, rec.Snapshot(15000, new(LabMode.Doubles, 5)).Progress);
        Assert.Equal(4, rec.Snapshot(35000, new(LabMode.Clicks, 5)).Progress);
        Assert.Equal(0, rec.Snapshot(35000, new(LabMode.Clicks, 4)).Progress);
        Assert.Equal(1, rec.Snapshot(35000, new(LabMode.Clicks, 1)).Progress);
    }

    [Fact]
    public void ClicksBeyondTheGoalAreNamed()
    {
        var rec = new LabRecorder(4, 1000, 0);
        for (int i = 0; i < 33; i++) { rec.Add(E(100 * i + 1, LeftDown)); rec.Add(E(100 * i + 40, LeftUp)); }

        Assert.Equal(3, rec.Snapshot(35000, new(LabMode.Clicks)).Extra);
        Assert.Equal(0, rec.Snapshot(35000, new(LabMode.Clicks, 2)).Extra);
        Assert.Equal(0, rec.Snapshot(35000, new(LabMode.Doubles)).Extra);
    }

    [Fact]
    public void WheelStepsTakenBackDoNotReachTheGoal()
    {
        var rec = new LabRecorder(4, 1000, 0);
        long t = 1;
        for (int i = 0; i < 12; i++) rec.Add(E(t += 50, Wheel, 120));
        for (int i = 0; i < 6; i++) rec.Add(E(t += 50, Wheel, -120));
        var r = rec.Snapshot(35000, new(LabMode.Slow));

        Assert.Equal(12, r.Progress);
        Assert.Equal(6, r.Reached);
        Assert.True(r.BelowGoal);
    }

    [Fact]
    public void MotionNeighborInvalidatesAutoTimeAndBinsRespectHalfOpenBounds()
    {
        var rec = new LabRecorder(-1, 1000, 100, 5100);
        rec.Add(E(100, 0));
        rec.Add(E(100, HorizontalWheel, 1));
        rec.Add(E(1099, HorizontalWheel, 1));
        rec.Add(E(1100, HorizontalWheel, 1));
        rec.Add(E(5099, HorizontalWheel, 1));
        rec.Add(E(5100, HorizontalWheel, 1));
        var r = rec.Snapshot(5500, new(LabMode.Fast, Axis: WheelAxis.Horizontal));
        Assert.Null(r.Reports[0].AtMs);
        Assert.Equal([1, 1, 0, 0, 1], r.Horizontal.TimedReportsBySecond);
        Assert.Equal(4 / 120.0, r.Progress);
    }

    [Fact]
    public void AutoLocksFirstActionAndCapIsExplicit()
    {
        var rec = new LabRecorder(-1, 1000, 0);
        rec.Add(E(1, 0, id: 2));
        rec.Add(E(2, LeftDown));
        rec.Add(E(3, LeftUp, id: 2));
        for (int i = 0; i < LabRecorder.Capacity; i++) rec.Add(E(4 + i, Wheel, 12));
        var r = rec.Snapshot(50_000, new());
        Assert.Equal(4, r.DeviceId);
        Assert.True(r.Buttons[0].Incomplete);
        Assert.Equal(1, r.Dropped);
    }
}
