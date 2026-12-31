namespace PulseLab.Core;

/// <summary>
/// Finds the rate that Windows asked the mouse at. Over USB it asks every 125 µs times a power of two, so the reports only
/// have to decide between those. No single interval decides: when reports come alternately late and early, none of them
/// may be as long as the period. See docs/measurement-model.md.
/// </summary>
public static class MouseRate
{
    /// <summary>One USB microframe.</summary>
    private const double ShortestPeriodMs = 0.125;

    /// <summary>Full and low speed count in frames of a millisecond.</summary>
    private const double ShortestFullSpeedMs = 1;

    /// <summary>125 Hz. Windows can also ask every 16 or 32 ms, but a slow hand on a 125 Hz mouse would look like that too.</summary>
    private const double LongestPeriodMs = 8;

    private const int StretchLength = 100;
    private const double PaceTolerance = 0.02;
    private const double SingleStepShare = 0.1;

    /// <summary>Short gaps begin in the same half this often. Without slipping it is about half of them.</summary>
    private const double SlipShare = 0.8;

    /// <param name="intervals">In the order they were recorded, in milliseconds.</param>
    /// <param name="portRateHz">How often Windows asks the mouse, or null when that is not known. It only says where the list of
    /// rates begins. The mouse, a receiver or a hub can be slower.</param>
    /// <returns>Known is false when no USB rate fits. The period is then the median interval, or zero when that is too short for any mouse.</returns>
    public static (double PeriodMs, bool Known) Find(IReadOnlyList<double> intervals, int? portRateHz = null)
    {
        ArgumentNullException.ThrowIfNull(intervals);
        if (intervals.Count == 0) return (0, false);
        double shortest = portRateHz is > 0 and <= 1000 ? ShortestFullSpeedMs : ShortestPeriodMs;

        // The pace of the whole mouse. Delays inside a stretch cancel out, because the reports after them come early.
        double[] pace = Stretches(intervals);
        for (double period = shortest; period <= LongestPeriodMs; period *= 2)
            if (pace.Count(ms => Math.Abs(ms - period) <= PaceTolerance * period) * 2 >= pace.Length) return (period, true);

        // A slow hand leaves reports out, so the pace is lower. The others still come a whole number of periods apart.
        Array.Sort(pace);
        double usualPace = DeliveryAnalysis.Percentile(pace, 0.5), best = 0, bestMiss = double.MaxValue;
        for (double period = shortest; period <= LongestPeriodMs && usualPace >= period * (1 - PaceTolerance); period *= 2)
        {
            double tolerance = Math.Min(0.1, period * 0.2), miss = 0;
            int single = 0;
            foreach (double ms in intervals)
            {
                miss += Math.Abs(ms - (Math.Round(ms / period) * period));
                if (Math.Abs(ms - period) <= tolerance) single++;
            }

            miss /= intervals.Count;
            if (single >= SingleStepShare * intervals.Count && miss <= tolerance && miss / period < bestMiss) (best, bestMiss) = (period, miss / period);
        }

        if (best > 0)
        {
            bool room = best * 2 <= LongestPeriodMs && usualPace >= best * 2 * (1 - PaceTolerance);
            return (room && Slips(intervals, best) ? best * 2 : best, true);
        }

        double median = DeliveryAnalysis.Percentile([.. intervals.Order()], 0.5);
        return (median < ShortestPeriodMs / 2 ? 0 : median, false);
    }

    /// <summary>
    /// A wireless mouse can be half as fast as its receiver. A report that slips to the receiver's next turn is then only one turn
    /// ahead of the one after it, which looks like the faster rate. But such short gaps all begin in the second half of the
    /// mouse's period, while those of a mouse as fast as its receiver begin in both halves alike.
    /// Counted in stretches, because the two clocks drift apart.
    /// </summary>
    private static bool Slips(IReadOnlyList<double> intervals, double turnMs)
    {
        int same = 0, all = 0;
        long turn = 0;
        for (int from = 0; from < intervals.Count; from += StretchLength)
        {
            int even = 0, odd = 0;
            for (int i = from; i < Math.Min(from + StretchLength, intervals.Count); i++)
            {
                long turns = (long)Math.Round(intervals[i] / turnMs);
                if (turns == 1 && turn % 2 == 0) even++;
                else if (turns == 1) odd++;
                turn += turns;
            }

            same += Math.Max(even, odd);
            all += even + odd;
        }

        return same >= SlipShare * all;
    }

    /// <summary>The average interval of every hundred in a row. A shorter recording is one stretch.</summary>
    private static double[] Stretches(IReadOnlyList<double> intervals)
    {
        int length = Math.Min(StretchLength, intervals.Count);
        var averages = new double[intervals.Count / length];
        for (int i = 0; i < averages.Length * length; i++) averages[i / length] += intervals[i] / length;
        return averages;
    }
}
