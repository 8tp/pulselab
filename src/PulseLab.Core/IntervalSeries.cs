namespace PulseLab.Core;

/// <summary>Endpoint positions relative to the first primary report, including time in excluded intervals.</summary>
public sealed record IntervalSeries(double[] Values, double[] Fractions)
{
    public static IntervalSeries Build(TraceData data, DeliveryStats m)
    {
        if (m.ReportCount < 2 || m.SpanMs <= 0) return new([], []);
        double scale = 1000.0 / data.QpcFrequency;
        var series = new IntervalSeries(new double[m.ReportCount - 1], new double[m.ReportCount - 1]);
        long origin = 0;
        InputEvent previous = default;
        int i = -1;
        foreach (var e in data.Events)
        {
            if (e.DeviceId != m.PrimaryDeviceId || e.Source != m.PrimarySource) continue;
            if (i < 0) origin = e.Ticks;
            else
            {
                double fraction = (e.Ticks - origin) * scale / m.SpanMs;
                double last = i == 0 ? 0 : series.Fractions[i - 1];
                series.Fractions[i] = Math.Clamp(fraction, last, 1);
                series.Values[i] = fraction >= last && fraction <= 1 && TimingRules.CanTime(previous, e)
                    ? (e.Ticks - previous.Ticks) * scale : double.NaN;
            }
            previous = e;
            i++;
        }
        return series;
    }

    public int Bound(double fraction, bool inclusiveEnd = false)
    {
        int lo = 0, hi = Fractions.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (Fractions[mid] < fraction || (inclusiveEnd && Fractions[mid] == fraction)) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    public int Nearest(double fraction)
    {
        int index = Bound(fraction);
        if (index == 0 || index == Fractions.Length) return Math.Min(index, Fractions.Length - 1);
        return fraction - Fractions[index - 1] <= Fractions[index] - fraction ? index - 1 : index;
    }
}
