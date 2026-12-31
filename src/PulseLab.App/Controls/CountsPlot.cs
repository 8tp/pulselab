using System.Windows;
using System.Windows.Media;
using PulseLab.Core;

namespace PulseLab.App.Controls;

/// <summary>Left and right movement in each report, over the same time as the interval plot.</summary>
public sealed class CountsPlot : Plot
{
    private TraceView? _view;
    private double _start, _end = 1;

    public void Show(TraceView? view)
    {
        _view = view;
        (_start, _end) = (0, 1);
        InvalidateVisual();
    }

    public void SetView(double start, double end)
    {
        (_start, _end) = (start, end);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double seconds = _view is { Seconds: > 0 } ? _view.Seconds : 10;
        int first = 0, last = 0;
        double peak = 20;
        if (_view != null)
        {
            first = _view.Series.Bound(_start);
            last = _view.Series.Bound(_end, inclusiveEnd: true);
            peak = 1;
            for (int i = first; i < last; i++) peak = Math.Max(peak, Math.Abs((double)_view.Counts[i]));
        }

        peak *= 1.15;
        if (!Begin(dc, w => Axis.Linear(_start * seconds, _end * seconds, w, 60 * Unit), h => Axis.Linear(-peak, peak, h, 36 * Unit))) return;
        if (_view != null) Dots(dc, _view, first, last, seconds);
        End(dc, Loc.T("axis.time"), Loc.T("axis.counts"));
    }

    private void Dots(DrawingContext dc, TraceView view, int first, int last, double seconds)
    {
        var ink = Ink("Trace");
        double size = (last - first < Area.Width / 3 ? 3 : 1.5) * Unit;
        // Many reports share a pixel on a long view. Draw each occupied pixel once.
        var seen = new HashSet<(int, int)>();
        // Neighbouring dots overlap. The default rule would cut the overlap out again.
        var shape = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (var g = shape.Open())
        {
            for (int i = first; i < last; i++)
            {
                double x = X(view.Series.Fractions[i] * seconds) - size / 2, y = Y(view.Counts[i]) - size / 2;
                if (!seen.Add(((int)(x * PixelScale), (int)(y * PixelScale)))) continue;
                g.BeginFigure(new(x, y), true, true);
                g.LineTo(new(x + size, y), false, false);
                g.LineTo(new(x + size, y + size), false, false);
                g.LineTo(new(x, y + size), false, false);
            }
        }

        shape.Freeze();
        dc.DrawGeometry(ink, null, shape);
    }
}
