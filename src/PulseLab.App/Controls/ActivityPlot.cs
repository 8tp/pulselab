using System.Windows;
using System.Windows.Media;
using PulseLab.Core;

namespace PulseLab.App.Controls;

/// <summary>
/// USB transfers, Windows' mouse handling and the received reports on one clock, one row each. FromTick afar each row is
/// a row of bars with its own scale, from near every transfer and report is a line. Late reports are red.
/// </summary>
public sealed class ActivityPlot : ZoomPlot
{
    private const int Columns = 200;

    private UsbTimingReport? _report;
    private long[][] _rows = [[], [], []];
    private string[] _names = [];

    protected override bool HasData => _report != null;

    /// <summary>What can be seen, in ticks.</summary>
    private double FromTick => From * _report!.DurationTicks;
    private double Span => (To - From) * _report!.DurationTicks;

    public void Show(UsbTimingReport? report)
    {
        _report = report;
        _rows = report == null ? [[], [], []] : [report.DeviceInterruptTicks ?? report.UsbTicks, report.MouseApcTicks, report.ReceiptTicks];
        _names = [report?.DeviceInterruptTicks != null ? "timing.device" : "timing.usb", "timing.apc", report?.SelectedMouse != null ? "timing.selected" : "timing.raw"];
        SetView(0, 1);
    }

    /// <summary>Zoom in on one late report, wide enough to see the gap and the reports around it.</summary>
    public void Focus(long late)
    {
        if (_report is not { } report) return;
        double half = Math.Max((late - report.Before(late)) * 2.0, .008 * report.Frequency);
        SetView((late - half) / report.DurationTicks, (late + half) / report.DurationTicks);
    }

    protected override bool Choose(Point at)
    {
        if (_report?.LateTicks is not { Length: > 0 } late || at.Y < Area.Top + Area.Height * 2 / 3) return false;
        long nearest = late.MinBy(t => Math.Abs(X(Seconds(t)) - at.X));
        if (Math.Abs(X(Seconds(nearest)) - at.X) > 6 * Unit || Span < .03 * _report.Frequency) return false;
        Focus(nearest);
        return true;
    }

    protected override void Hover(Point at)
    {
        int row = (int)((at.Y - Area.Top) / Area.Height * 3);
        ToolTip = null;
        if (!Area.Contains(at) || row is < 0 or > 2) return;
        var ticks = _rows[row];
        if (Near)
        {
            int i = Array.BinarySearch(ticks, (long)(FractionAt(at) * _report!.DurationTicks));
            if (i < 0) i = ~i;
            if (i > 0 && (i == ticks.Length || Math.Abs(X(Seconds(ticks[i - 1])) - at.X) < Math.Abs(X(Seconds(ticks[i])) - at.X))) i--;
            if (ticks.Length == 0 || Math.Abs(X(Seconds(ticks[i])) - at.X) > 6 * Unit) return;
            ToolTip = string.Create(Loc.CurrentCulture, $"{Seconds(ticks[i]):0.0000} s") +
                (i == 0 ? "" : string.Create(Loc.CurrentCulture, $",  +{(ticks[i] - ticks[i - 1]) * 1000.0 / _report.Frequency:#,0.000} ms"));
            return;
        }

        int column = Math.Min((int)((at.X - Area.Left) / Area.Width * Columns), Columns - 1);
        double width = Span / Columns / _report!.Frequency, from = FromTick / _report.Frequency + column * width;
        string format = width < .01 ? "0.0000" : "0.00";
        ToolTip = $"{from.ToString(format, Loc.CurrentCulture)}–{(from + width).ToString(format, Loc.CurrentCulture)} s:  {Bins(ticks)[column].ToString("#,0", Loc.CurrentCulture)}";
    }

    private double Seconds(long ticks) => (double)ticks / _report!.Frequency;
    private int[] Bins(long[] ticks) => UsbTimingReport.Histogram(ticks, (long)FromTick, Math.Max(1, (long)Span), Columns);

    /// <summary>Close enough to draw every single one.</summary>
    private bool Near => _report != null && Span < .1 * _report.Frequency && _rows.Max(r => Bins(r).Sum()) <= Area.Width / (3 * Unit);

    protected override void OnRender(DrawingContext dc)
    {
        double seconds = _report?.Seconds ?? 10;
        if (!Begin(dc, w => Axis.Linear(From * seconds, To * seconds, w, 70 * Unit), _ => new Axis(0, 3, [], []))) return;
        double height = Area.Height / 3, line = Math.Max(1, Math.Round(PixelScale * Unit)) / PixelScale;
        bool near = Near;
        if (_report != null)
        {
            if (near) Gaps(dc, line);
            for (int row = 0; row < 3; row++) Row(dc, row, Area.Top + (row + 1) * height, height, near, line);
            if (!near) Marks(dc, Area.Bottom, height, line);
        }

        for (int row = 0; row < 3 && _names.Length > 0; row++)
        {
            double top = Area.Top + row * height;
            if (row > 0) dc.DrawLine(Hair("Dim"), new(Area.Left, Snap(top)), new(Area.Right, Snap(top)));
            dc.DrawText(Label(Loc.T(_names[row])), new(Area.Left + 10, top + 6));
            if (_report == null) continue;
            var total = Label(Bins(_rows[row]).Sum().ToString("#,0", Loc.CurrentCulture), "Dim");
            dc.DrawText(total, new(Area.Right - 10 - total.Width, top + 6));
        }

        End(dc, Loc.T("axis.time"));
    }

    private void Row(DrawingContext dc, int row, double bottom, double height, bool near, double line)
    {
        double step = Area.Width / Columns;
        if (!near && _report!.MotionTicks is { } motion)
        {
            var moved = Bins(motion);
            for (int i = 0; i < Columns; i++)
                if (moved[i] > 0) dc.DrawRectangle(Ink("TraceFill"), null, new Rect(Area.Left + i * step, bottom - 4, step + .5, 4));
        }

        if (near)
        {
            double from = FromTick, to = from + Span;
            foreach (long t in _rows[row])
            {
                if (t < from || t > to) continue;
                bool late = row == 2 && Array.BinarySearch(_report!.LateTicks ?? [], t) >= 0;
                dc.DrawRectangle(Ink(late ? "Bad" : "Trace"), null, new Rect(X(Seconds(t)) - line / 2, bottom - height + 30, late ? line * 2 : line, height - 36));
            }

            return;
        }

        var bins = Bins(_rows[row]);
        double peak = Math.Max(1, bins.Max());
        for (int i = 0; i < Columns; i++)
        {
            if (bins[i] == 0) continue;
            double h = (height - 30) * bins[i] / peak;
            dc.DrawRectangle(Ink("Trace"), null, new Rect(Area.Left + i * step, bottom - 6 - h, Math.Max(1, step - 1), h));
        }
    }

    private void Marks(DrawingContext dc, double bottom, double height, double line)
    {
        foreach (long t in _report!.LateTicks ?? [])
            if (t >= FromTick && t <= FromTick + Span) dc.DrawRectangle(Ink("Bad"), null, new Rect(X(Seconds(t)) - line, bottom - height + 30, line * 2, height - 30));
    }

    /// <summary>The time without a report, through all rows: what was there, and what was not?</summary>
    private void Gaps(DrawingContext dc, double line)
    {
        dc.PushOpacity(.22);
        foreach (long t in _report!.LateTicks ?? [])
        {
            double left = Math.Max(Area.Left, X(Seconds(_report.Before(t)))), right = Math.Min(Area.Right, X(Seconds(t)));
            if (right > left) dc.DrawRectangle(Ink("Bad"), null, new Rect(left, Area.Top, Math.Max(line, right - left), Area.Height));
        }

        dc.Pop();
    }
}
