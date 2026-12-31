using System.Windows;
using System.Windows.Media;
using PulseLab.Core;

namespace PulseLab.App.Controls;

/// <summary>Late reports of every run in a test, in the order they were recorded, with the median of each part as a line.</summary>
public sealed class TestPlot : Plot
{
    private static readonly TestPhase[] Phases = Enum.GetValues<TestPhase>();
    private ChangeTest? _test;

    public void Show(ChangeTest? test)
    {
        _test = test;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        const int Each = ChangeTest.RunsPerPhase;
        int most = Phases.SelectMany(p => _test?.Late(p) ?? []).DefaultIfEmpty(0).Max();
        double high = Math.Max(4, most) * 1.2;
        if (!Begin(dc, _ => new(.5, ChangeTest.TotalRuns + .5, [.. Enumerable.Range(1, ChangeTest.TotalRuns)], [], Format: "0"),
            h => Axis.Linear(-.05 * high, high, h, 34 * Unit) with { Minor = [] })) return;

        var edge = Hair("Dim");
        foreach (int i in new[] { 1, 2 }) dc.DrawLine(edge, new(Snap(X(i * Each + .5)), Area.Top), new(Snap(X(i * Each + .5)), Area.Bottom));
        foreach (var phase in Phases)
        {
            if (_test?.Late(phase) is not { Count: > 0 } late) continue;
            int start = (int)phase * Each;
            double median = Snap(Y(_test.Median(phase)));
            dc.DrawLine(new Pen(Ink("Trace"), 1) { DashStyle = new([5, 4], 0) }, new(X(start + .5), median), new(X(start + Each + .5), median));
            for (int i = 0; i < Math.Min(late.Count, Each); i++) dc.DrawEllipse(Ink("Trace"), null, new(X(start + i + 1), Y(late[i])), 4, 4);
        }

        End(dc, yTitle: Loc.T("result.late"));
        foreach (var phase in Phases)
        {
            var text = Label(TestText.Phase(phase), _test?.Next == phase ? "Text" : "Dim");
            dc.DrawText(text, new(X((int)phase * Each + 2) - text.Width / 2, ActualHeight - text.Height - Unit));
        }
    }
}
