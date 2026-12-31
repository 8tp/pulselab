using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PulseLab.Core;

namespace PulseLab.App.Views;

/// <summary>One run: the plots, the report rate, the late reports, the score, the numbers and earlier runs of the same setup.</summary>
public partial class ResultView : UserControl
{
    private sealed record LateRow(string Number, string Time, string Interval, string Moving, double Opacity, LateReport Report);
    private sealed record RepeatRow(string When, string Score, string Rate, string Late, string Path);

    private const double ShortHeight = 580;
    private TraceView? _view;
    private bool _repeats;

    public event Action<string>? RunOpenRequested;

    /// <summary>The reader wants to know what can be done about this run.</summary>
    public event Action? TryRequested;

    public ResultView()
    {
        InitializeComponent();
        Intervals.ViewChanged += (start, end) =>
        {
            Counts.SetView(start, end);
            ResetZoom.Visibility = Intervals.IsZoomed ? Visibility.Visible : Visibility.Collapsed;
        };
        // A short window has no room for both lists. The Runs page has the same runs.
        SizeChanged += (_, e) => RepeatPane.Visibility = _repeats && e.NewSize.Height >= ShortHeight ? Visibility.Visible : Visibility.Collapsed;
        Show(null);
    }

    public void Show(TraceView? view)
    {
        _view = view;
        var ready = view == null ? Visibility.Collapsed : Visibility.Visible;
        Prompt.Visibility = view == null ? Visibility.Visible : Visibility.Collapsed;
        LatePane.Visibility = ready;
        NumbersPane.Visibility = view?.Metrics.IntervalCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        FindingRow.Visibility = Visibility.Collapsed;
        TryButton.Visibility = view?.Finding.Kind is FindingKind.Stopped or FindingKind.LowRate or FindingKind.Queued or FindingKind.Late ? Visibility.Visible : Visibility.Collapsed;
        _repeats = false;
        RepeatPane.Visibility = Visibility.Collapsed;
        Counts.Show(view);
        Distribution.Show(view);
        Intervals.Show(view);
        Rate.Text = Late.Text = Score.Text = "—";
        Late.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        ScoreInfo.ToolTip = Loc.T("score.timingTip");
        LateInfo.ToolTip = Loc.T("tip.over");
        if (view == null) return;

        var m = view.Metrics;
        Ui.ShowScore(Score, ScoreInfo, view.Score);
        if (m.IntervalCount > 0)
        {
            Rate.Text = m.ReportRateHz.ToString("#,0", Loc.CurrentCulture);
            Late.Text = m.LateMovingCount.ToString("#,0", Loc.CurrentCulture);
            Late.SetResourceReference(TextBlock.ForegroundProperty, m.LateMovingCount > 0 ? "BadBrush" : "TextBrush");
        }

        // The number of late reports says it already. Anything else needs a sentence.
        void Sentence(string text, string tip, string color)
        {
            FindingRow.Visibility = Visibility.Visible;
            FindingText.Text = text;
            FindingText.SetResourceReference(TextBlock.ForegroundProperty, color);
            FindingInfo.ToolTip = tip;
        }

        bool counted = view.Finding.Kind is FindingKind.Late or FindingKind.Clean;
        if (counted) LateInfo.ToolTip = view.Detail();
        else Sentence(TraceView.Title(view.Finding, view.Data.Metadata.TargetRateHz), view.Detail(), "BadBrush");
        if (counted && view.Flags.HasFlag(RunIssue.BelowPortRate))
            Sentence(Loc.T("port.title", view.Data.Metadata.PortRateHz ?? 0), Loc.T("port.tip", Loc.T("mouse.target")), "TextBrush");
        else if (counted && view.Flags.HasFlag(RunIssue.UnusualRate)) Sentence(Loc.T("rate.unusual"), Loc.T("note.unusual"), "TextBrush");

        Numbers.Children.Clear();
        foreach (var row in Rows(view)) Numbers.Children.Add(Ui.Row(row.Label, row.Value, row.Unit, row.Tip, row.Bad ? "Bad" : "Text"));

        LateInterval.Header = Loc.T("axis.interval", view.Unit);
        LateList.ItemsSource = m.LateReports.Select((late, i) => new LateRow((i + 1).ToString(Loc.CurrentCulture),
            late.Seconds.ToString("0.000", Loc.CurrentCulture), view.Number(late.IntervalMs),
            Loc.T(late.Moving ? "late.yes" : "late.no"), late.Moving ? 1 : .6, late)).ToArray();
        LatePane.Visibility = m.LateReports.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    internal readonly record struct Number(string Label, string Value, string Unit, string? Tip, bool Bad = false);

    /// <summary>The measurement table, shared by the screen and the saved image.</summary>
    internal static IEnumerable<Number> Rows(TraceView view)
    {
        var m = view.Metrics;
        if (m.IntervalCount == 0) yield break;
        var culture = Loc.CurrentCulture;
        yield return new(Loc.T("metric.median"), view.Number(m.MedianMs), view.Unit, null);
        yield return new(Loc.T("metric.error"), (m.TimingError * 100).ToString("0.0", culture), "%", Loc.T("tip.error"));
        yield return new(Loc.T("metric.iqr"), view.Number(m.IqrMs), view.Unit, Loc.T("resultTip.interquartileRangeOfValidIntervals"));
        yield return new(Loc.T("metric.p99"), view.Number(m.P99Ms), view.Unit, null);
        yield return new(Loc.T("metric.p999"), view.Number(m.P999Ms), view.Unit, null);
        yield return new(Loc.T("metric.max"), view.Number(m.LongestMs), view.Unit, null, m.LateReports.Any(late => late.Moving && late.IntervalMs >= m.LongestMs));
        yield return new($"{Loc.T("metric.late")} (> {view.Short(m.PeriodMs * 2)})", m.LateMovingCount.ToString("#,0", culture), "", Loc.T("tip.over"), m.LateMovingCount > 0);
        yield return new(Loc.T("result.buffered"), m.BufferedReportCount.ToString("#,0", culture), "",
            Loc.T("resultTip.reportsThatArrivedInThe") + (m.LargestBatch > 1 ? "\n\n" + Loc.T("tip.batch", m.LargestBatch) : ""), m.BufferedShare > .05);
    }

    /// <summary>Earlier runs with the same mouse, rate and load. Hidden until there is something to compare.</summary>
    internal void ShowRepeats(MatchingRuns? matching, string? currentPath)
    {
        var runs = matching?.Comparable ?? [];
        _repeats = _view != null && runs.Count > 1;
        RepeatPane.Visibility = _repeats && (ActualHeight == 0 || ActualHeight >= ShortHeight) ? Visibility.Visible : Visibility.Collapsed;
        if (_view == null || matching == null || runs.Count < 2) return;
        RepeatInfo.ToolTip = Loc.T("tip.repeats") + (matching.Excluded.Count == 0 ? "" : "\n\n" + Loc.T("compare.excluded") + ": " +
            string.Join(", ", matching.Excluded.GroupBy(e => e.Reason).OrderByDescending(g => g.Count()).Select(g => $"{ResultText.Reason(g.Key)} ({g.Count()})")));
        var rows = runs.Take(50).Select(run => new RepeatRow(HistoryView.When(run.RecordedUtc),
            run.Score.Text(Loc.CurrentCulture), run.Metrics.ReportRateHz.ToString("#,0", Loc.CurrentCulture),
            run.Metrics.LateMovingCount.ToString("#,0", Loc.CurrentCulture), run.Path)).ToArray();
        RepeatList.ItemsSource = rows;
        RepeatList.SelectedItem = rows.FirstOrDefault(r => r.Path.Equals(currentPath, StringComparison.OrdinalIgnoreCase));
    }

    internal void SelectLateForPreview(int index) => LateList.SelectedIndex = index;

    private void OnTryClick(object sender, RoutedEventArgs e) => TryRequested?.Invoke();

    private void OnResetZoom(object sender, RoutedEventArgs e)
    {
        LateList.SelectedItem = null;
        Intervals.SetView(0, 1);
    }

    private void OnLateSelected(object sender, SelectionChangedEventArgs e)
    {
        if (LateList.SelectedItem is not LateRow { Report: var late } || _view == null) return;
        // Wide enough to see the gap and a few dozen reports around it.
        Intervals.Focus(late.Seconds - late.IntervalMs / 2000, (late.IntervalMs * 3 + _view.Metrics.PeriodMs * 60) / 1000);
    }

    private void OnRepeatOpen(object sender, MouseButtonEventArgs e)
    {
        if (Ui.OnRow(sender, e)) OpenRepeat();
    }

    private void OnRepeatKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OpenRepeat();
    }

    private void OpenRepeat()
    {
        if (RepeatList.SelectedItem is RepeatRow row) RunOpenRequested?.Invoke(row.Path);
    }
}
