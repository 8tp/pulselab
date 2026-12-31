namespace PulseLab.Core;

/// <summary>Which pairs of neighbouring reports give an interval worth measuring.</summary>
public static class TimingRules
{
    /// <summary>Both reports come from the same mouse, each has its own time, and the clock moved forward.</summary>
    public static bool CanTime(in InputEvent prev, in InputEvent cur) =>
        prev.DeviceId == cur.DeviceId && prev.Source == cur.Source &&
        cur.Ticks > prev.Ticks && prev.HasOwnStamp && cur.HasOwnStamp;

    /// <summary>
    /// Says why a pair was skipped: true when the queue is the reason, false when the clock is.
    /// </summary>
    public static bool SkippedForQueue(in InputEvent prev, in InputEvent cur) =>
        !prev.HasOwnStamp || !cur.HasOwnStamp || prev.Batch == cur.Batch || Math.Max(prev.BatchLength, cur.BatchLength) > 1;
}
