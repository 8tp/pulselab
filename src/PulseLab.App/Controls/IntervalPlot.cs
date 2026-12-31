using System.Windows;
using System.Windows.Media;
using PulseLab.Core;

namespace PulseLab.App.Controls;

/// <summary>
/// Time since the previous report, over the run. Late reports are numbered crosses.
/// </summary>
public sealed class IntervalPlot : ZoomPlot
{
    private TraceView? _view;

    protected override bool HasData => _view != null;

    public void Show(TraceView? view)
    {
        _view = view;
        SetView(0, 1);
    }

    /// <summary>Zoom in on one moment, in seconds from the first report.</summary>
    public void Focus(double seconds, double width)
    {
        if (_view is not { Seconds: > 0 } view) return;
        double half = width / view.Seconds / 2;
        SetView(seconds / view.Seconds - half, seconds / view.Seconds + half);
    }

    protected override void Hover(Point at)
    {
        var series = _view!.Series;
        double fraction = FractionAt(at);
        int i = series.Values.Length == 0 ? -1 : series.Nearest(fraction);
        ToolTip = i >= 0 && double.IsFinite(series.Values[i]) && Math.Abs(series.Fractions[i] - fraction) * Area.Width <= 6 * (To - From)
            ? string.Create(Loc.CurrentCulture, $"{series.Fractions[i] * _view.Seconds:0.0000} s,  {_view.Number(series.Values[i])} {_view.Unit}") : null;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var m = _view?.Metrics;
        double unit = _view?.PerMs ?? 1000, seconds = _view is { Seconds: > 0 } ? _view.Seconds : 10;
        double period = m is { PeriodMs: > 0 } ? m.PeriodMs : .125;
        double low = period * .5, high = period * 12;
        if (m is { IntervalCount: > 0 })
        {
            low = Math.Clamp(m.P01Ms * .8, period * .1, period * .56);
            high = Math.Max(m.LongestMs * 1.45, period * 3);
        }

        if (!Begin(dc, w => Axis.Linear(From * seconds, To * seconds, w, 70 * Unit), h => Axis.Logarithmic(low * unit, high * unit, h / Unit))) return;
        if (_view != null) Trace(dc, _view, seconds);
        End(dc, Loc.T("axis.time"), Loc.T("axis.interval", _view?.Unit ?? "µs"));
    }

    private void Trace(DrawingContext dc, TraceView view, double seconds)
    {
        var (values, at) = (view.Series.Values, view.Series.Fractions);
        double limit = view.Metrics.PeriodMs * 2, floor = YAxis.Min;
        int first = view.Series.Bound(From), last = view.Series.Bound(To, inclusiveEnd: true);
        int columns = Math.Max(1, (int)Math.Round(Area.Width * PixelScale));
        double Column(int i) => (at[i] - From) / (To - From) * columns;
        var ink = Ink("Trace");
        var shape = new StreamGeometry();
        using (var g = shape.Open())
        {
            if (last - first > columns * 2)
            {
                // More reports than pixels: draw the lowest to the highest value in each pixel column.
                int column = -1;
                double min = 0, max = 0;
                void Flush()
                {
                    if (column < 0) return;
                    double x = Area.Left + column / PixelScale, top = Y(max * view.PerMs), bottom = Math.Max(top + 1 / PixelScale, Y(min * view.PerMs));
                    g.BeginFigure(new(x, top), true, true);
                    g.LineTo(new(x + 1 / PixelScale, top), false, false);
                    g.LineTo(new(x + 1 / PixelScale, bottom), false, false);
                    g.LineTo(new(x, bottom), false, false);
                }

                for (int i = first; i < last; i++)
                {
                    double v = values[i];
                    if (!(v > 0) || v > limit) continue;
                    int c = Math.Min((int)Column(i), columns - 1);
                    if (c != column) { Flush(); column = c; min = max = v; }
                    else { min = Math.Min(min, v); max = Math.Max(max, v); }
                }

                Flush();
            }
            else
            {
                bool open = false;
                for (int i = Math.Max(0, first - 1); i < Math.Min(last + 1, values.Length); i++)
                {
                    double v = values[i];
                    if (!(v > 0) || v > limit) { open = false; continue; }
                    var point = new Point(X(at[i] * seconds), Y(Math.Max(v * view.PerMs, floor)));
                    if (last - first < columns / 5) dc.DrawEllipse(ink, null, point, 2 * Unit, 2 * Unit);
                    if (open) g.LineTo(point, true, true); else g.BeginFigure(point, false, false);
                    open = true;
                }
            }
        }

        shape.Freeze();
        dc.DrawGeometry(last - first > columns * 2 ? ink : null, last - first > columns * 2 ? null : new Pen(ink, Unit), shape);
        Late(dc, view);
    }

    private void Late(DrawingContext dc, TraceView view)
    {
        var late = view.Metrics.LateReports;
        double foot = Y(Math.Min(view.Metrics.P99Ms, view.Metrics.PeriodMs * 1.6) * view.PerMs), arm = 4 * Unit;
        double lastX = double.NegativeInfinity, lastY = 0, from = XAxis.Min, to = XAxis.Max;
        int inView = late.Count(l => l.Seconds >= from && l.Seconds <= to);
        for (int i = 0; i < late.Count; i++)
        {
            var (seconds, ms, moving, _) = late[i];
            if (seconds < from || seconds > to) continue;
            // A gap while the mouse rests is not the mouse's fault, so it is not red.
            string color = moving ? "Bad" : "Dim";
            double x = X(seconds), y = Y(ms * view.PerMs);
            dc.DrawLine(Hair(color), new(Snap(x), foot), new(Snap(x), y));
            var pen = new Pen(Ink(color), 1.5 * Unit);
            dc.DrawLine(pen, new(x - arm, y - arm), new(x + arm, y + arm));
            dc.DrawLine(pen, new(x + arm, y - arm), new(x - arm, y + arm));
            if (inView > 60 || (x - lastX < 26 * Unit && Math.Abs(y - lastY) < 14 * Unit)) continue;
            var number = Label((i + 1).ToString(Loc.CurrentCulture));
            double left = x + 8 * Unit + number.Width > Area.Right - 2 ? x - 8 * Unit - number.Width : x + 8 * Unit;
            dc.DrawText(number, new(left, y - number.Height / 2));
            (lastX, lastY) = (x, y);
        }
    }
}
