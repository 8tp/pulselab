using System.Windows;
using System.Windows.Media;
using PulseLab.Core;

namespace PulseLab.App.Controls;

/// <summary>Reaction time of each trial, with the median as a line.</summary>
public sealed class TrialPlot : Plot
{
    private double[] _times = [];

    public void Show(double[] times)
    {
        _times = times;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        int count = Math.Max(_times.Length, 1);
        double low = _times.Length == 0 ? 100 : _times.Min(), high = _times.Length == 0 ? 300 : _times.Max();
        double room = Math.Max(8, (high - low) * .2);
        (low, high) = (Math.Max(0, low - room), high + room);
        if (!Begin(dc, w => Axis.Linear(.5, (_times.Length == 0 ? 10 : count) + .5, w, 40 * Unit) with { Minor = [] },
            h => Axis.Linear(low, high, h, 34 * Unit))) return;
        if (_times.Length > 0)
        {
            double median = DeliveryAnalysis.Percentile(_times.Order().ToArray(), .5);
            dc.DrawLine(new Pen(Ink("Trace"), 1) { DashStyle = new([5, 4], 0) }, new(Area.Left, Snap(Y(median))), new(Area.Right, Snap(Y(median))));
            for (int i = 0; i < _times.Length; i++) dc.DrawEllipse(Ink("Trace"), null, new(X(i + 1), Y(_times[i])), 3.5, 3.5);
        }

        End(dc, Loc.T("axis.trial"), "ms");
    }
}
