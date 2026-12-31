using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PulseLab.Core;

namespace PulseLab.App.Controls;

/// <summary>
/// Wheel steps per report as bars, in report order because queued reports have no time of their own.
/// A bar against the scroll direction uses the warning colour. The line is the net travel on its own scale.
/// </summary>
public sealed class WheelPlot : Plot
{
    private WheelPoint[] _points = [];

    public void Show(WheelResult? wheel)
    {
        _points = wheel?.Points.TakeLast(240).ToArray() ?? [];
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_points.Length == 0 || Area.IsEmpty) return;
        int i = (int)((e.GetPosition(this).X - Area.Left) / Area.Width * _points.Length);
        if (i < 0 || i >= _points.Length) { ToolTip = null; return; }
        var p = _points[i];
        string gap = p.IntervalMs is double ms ? ms.ToString(",  0.## ms", Loc.CurrentCulture) : "";
        ToolTip = string.Create(Loc.CurrentCulture, $"#{p.Report},  {p.Delta / 120.0:+0.###;-0.###;0},  Σ {p.NetSteps:0.###}{gap}");
    }

    protected override void OnRender(DrawingContext dc)
    {
        int count = Math.Max(_points.Length, 1), offset = _points.Length == 0 ? 0 : _points[0].Report - 1;
        double peak = 1.2 * Math.Max(1, _points.Select(p => Math.Abs(p.Delta / 120.0)).DefaultIfEmpty(1).Max());
        double travel = Math.Max(.001, _points.Select(p => Math.Abs(p.NetSteps)).DefaultIfEmpty(1).Max());
        if (!Begin(dc, w => Axis.Linear(0, _points.Length == 0 ? 40 : count, w, 60 * Unit), h => Axis.Linear(-peak, peak, h, 30 * Unit))) return;
        double step = Area.Width / count, width = Math.Clamp(step * .7, 1, 12), zero = Y(0);
        dc.DrawLine(Hair("Dim"), new(Area.Left, Snap(zero)), new(Area.Right, Snap(zero)));
        var line = new StreamGeometry();
        using (var g = line.Open())
        {
            for (int i = 0; i < _points.Length; i++)
            {
                var p = _points[i];
                double x = Area.Left + (i + .5) * step, y = Y(p.Delta / 120.0);
                dc.DrawRectangle(Ink(p.Reversal || p.Opposite ? "Bad" : "Trace"), null,
                    new Rect(x - width / 2, Math.Min(y, zero), width, Math.Max(1, Math.Abs(y - zero))));
                var net = new Point(x, zero - p.NetSteps / travel * Area.Height * .46);
                if (i == 0) g.BeginFigure(net, false, false); else g.LineTo(net, true, true);
            }
        }

        dc.DrawGeometry(null, new Pen(Ink("Text"), 1.25), line);
        End(dc, Loc.T("mouse.reports"), Loc.T("lab.steps"));
    }
}
