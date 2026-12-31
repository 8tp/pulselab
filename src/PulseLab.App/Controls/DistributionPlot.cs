using System.Windows;
using System.Windows.Media;
using PulseLab.Core;

namespace PulseLab.App.Controls;

/// <summary>Share of reports per interval bin around the median. Late reports fall outside and are counted elsewhere.</summary>
public sealed class DistributionPlot : Plot
{
    private TraceView? _view;

    public void Show(TraceView? view)
    {
        _view = view;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_view is not { Metrics.IntervalCount: > 0 } view)
        {
            if (Begin(dc, w => Axis.Linear(80, 170, w, 60 * Unit), h => Axis.Linear(0, 10, h, 36 * Unit)))
                End(dc, Loc.T("axis.interval", "µs"), Loc.T("axis.share"));
            return;
        }

        var m = view.Metrics;
        double unit = view.PerMs, tick = 1000.0 / view.Data.QpcFrequency * unit, median = m.MedianMs * unit;
        double spread = 2.1 * Math.Max(Math.Max(m.P99Ms - m.MedianMs, m.MedianMs - m.P01Ms) * unit, Math.Max(median * .01, tick * 10));
        double low = Math.Max(0, median - spread), high = Math.Min(median + spread, 2 * m.PeriodMs * unit);
        if (high <= median) high = median + spread;
        // A bin narrower than the clock would leave empty teeth.
        double bin = Math.Max(1, Math.Round(Axis.Nice((high - low) / 45) / tick)) * tick;
        low = Math.Floor(low / bin) * bin;
        var bins = new double[Math.Max(1, (int)Math.Ceiling((high - low) / bin))];
        high = low + bins.Length * bin;
        foreach (double ms in m.IntervalsMs)
        {
            // Half a tick keeps a value that sits exactly on an edge in one bin.
            int i = (int)Math.Floor((ms * unit - low + tick / 2) / bin);
            if (i >= 0 && i < bins.Length) bins[i] += 100.0 / m.IntervalCount;
        }

        double peak = bins.Max();
        if (!Begin(dc, w => Axis.Linear(low, high, w, 60 * Unit), h => Axis.Linear(0, peak * 1.12, h, 36 * Unit))) return;
        StreamGeometry Outline(bool fill)
        {
            var shape = new StreamGeometry();
            using var g = shape.Open();
            g.BeginFigure(new(X(low), Y(0)), fill, false);
            for (int i = 0; i < bins.Length; i++)
            {
                g.LineTo(new(X(low + i * bin), Y(bins[i])), !fill, false);
                g.LineTo(new(X(low + (i + 1) * bin), Y(bins[i])), !fill, false);
            }

            g.LineTo(new(X(high), Y(0)), !fill, false);
            return shape;
        }

        dc.DrawGeometry(Ink("TraceFill"), null, Outline(true));
        dc.DrawGeometry(null, new Pen(Ink("Trace"), 1.25 * Unit), Outline(false));
        End(dc, Loc.T("axis.interval", view.Unit), Loc.T("axis.share"));
    }
}
