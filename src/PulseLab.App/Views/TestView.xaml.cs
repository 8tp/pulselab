using System.IO;
using System.Windows;
using System.Windows.Controls;
using PulseLab.Core;

namespace PulseLab.App.Views;

/// <summary>
/// Did a change help? Three runs before it, three with it, three after it was undone. The runs carry the test, so this
/// page only reads them: it goes on after a restart, and every earlier test can be opened again.
/// </summary>
public partial class TestView : UserControl
{
    private static readonly double[] RunWidths = [30, 170, 140, 80, 110, 80, 0, 90];
    private static readonly double[] TestWidths = [140, 300, 0, 90];

    private readonly HistoryReader _history = new();
    private IReadOnlyList<ChangeTest> _tests = [];
    private ChangeTest _test = New(ChangeTest.Changes[1]);
    private string _setup = "";
    private bool _filling;

    /// <summary>Record the next run. The second part is the first run of the test, which this one has to match.</summary>
    internal event Action<TestMark, TraceMetadata?>? RunRequested;

    internal event Action<string>? RunOpenRequested;

    public TestView()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => { if (!IsVisible) _history.Cancel(); };
    }

    private static ChangeTest New(string change) => new(Guid.NewGuid().ToString("N"), change, []);

    /// <param name="setup">The mouse, rate and PC load that a new test would use.</param>
    public async void Refresh(string setup)
    {
        _setup = setup;
        RecordButton.IsEnabled = false; // until it is known which run comes next
        ShowTest();
        try
        {
            Show(await _history.Read(this, MouseView.DataDirectory));
            RecordButton.IsEnabled = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write("Runs for the test", ex);
            Detail.Text = Loc.T("history.couldNotReadSavedRuns") + ex.Message;
        }
    }

    private void Show(IReadOnlyList<RunSummary> runs)
    {
        bool first = _tests.Count == 0 && _test.Runs.Count == 0;
        _tests = ChangeTest.Find(runs);
        // The first time, go on with the newest test. A new one that has no run yet stays open.
        _test = _tests.FirstOrDefault(t => t.Id == _test.Id) ?? (_test.Runs.Count > 0 ? New(_test.Change) : first && _tests.Count > 0 ? _tests[0] : _test);
        ShowTest();
    }

    public void Record()
    {
        if (RecordButton.IsEnabled && _test.Next is { } next) RunRequested?.Invoke(new(_test.Id, next, _test.Change), _test.First?.Metadata);
    }

    // ---- The page ----

    private void ShowTest()
    {
        _filling = true;
        ChangeBox.ItemsSource = ChangeTest.Changes.Select(TestText.Change).ToArray();
        ChangeBox.SelectedIndex = Math.Max(0, ChangeTest.Changes.ToList().IndexOf(_test.Change));
        // Once a run is recorded, the change is a fact.
        ChangeName.Text = TestText.Change(_test.Change);
        ChangeName.Visibility = _test.Runs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ChangeBox.Visibility = _test.Runs.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        _filling = false;

        Setup.Text = _test.First is { } first ? Facts(first) : _setup;
        Headline.Text = TestText.Title(_test);
        Detail.Text = TestText.Detail(_test);
        HeadlineInfo.ToolTip = TestText.Tip(_test);
        HeadlineInfo.Visibility = HeadlineInfo.ToolTip == null ? Visibility.Collapsed : Visibility.Visible;
        RecordButton.Content = Loc.T("test.record", _test.Done + 1, ChangeTest.TotalRuns);
        RecordButton.Visibility = _test.Next == null ? Visibility.Collapsed : Visibility.Visible;
        NewButton.Visibility = _test.Runs.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        Chart.Show(_test);
        ShowRuns();
        ShowEarlier();
    }

    private static string Facts(RunSummary run) =>
        $"{SheetView.MouseName(run.Metadata)}, {(run.Metadata.TargetRateHz ?? run.Metrics.PeriodRateHz).ToString("#,0", Loc.CurrentCulture)} Hz, {ResultText.Load(run.Load)}";

    private void ShowRuns()
    {
        Rows.Children.Clear();
        if (_test.Runs.Count == 0) return;
        TextBlock Head(string key) => Ui.Right(Loc.T(key), "Dim");
        Rows.Children.Add(Ui.Cells(RunWidths, null, null, Ui.Text(Loc.T("runs.recorded"), "Dim"), Head("metric.late"), Head("metric.max"), Head("score.title")));
        int number = 0;
        foreach (var run in _test.Runs)
        {
            string color = run.Counts ? "Text" : "Dim";
            string longest = run.Run.LongestLateMs is { } ms ? ms.ToString("0.00", Loc.CurrentCulture) + " ms" : "—";
            var note = Ui.Text(run.Counts ? ResultText.Route(run.Run.Metadata) ?? "" : $"{Loc.T("test.refused")}: {TestText.Refusal(run)}", "Dim");
            note.ToolTip = note.Text.Length > 0 ? note.Text : null;
            var open = Ui.Button(Loc.T("system.open"), (_, _) => RunOpenRequested?.Invoke(run.Run.Path));
            open.HorizontalAlignment = HorizontalAlignment.Right;
            var row = Ui.Cells(RunWidths, run.Counts ? Ui.Text((++number).ToString(Loc.CurrentCulture), "Dim") : null, Ui.Text(TestText.Phase(run.Phase), color),
                Ui.Text(HistoryView.When(run.Run.RecordedUtc), color), Ui.Right(run.Late.ToString("#,0", Loc.CurrentCulture), color), Ui.Right(longest, color),
                Ui.Right(run.Run.Score.Text(Loc.CurrentCulture), color), note, open);
            note.Margin = new(24, 0, 12, 0);
            row.MinHeight = 30;
            Rows.Children.Add(Ui.Line());
            Rows.Children.Add(row);
        }
    }

    private void ShowEarlier()
    {
        Earlier.Children.Clear();
        var others = _tests.Where(t => t.Id != _test.Id).ToArray();
        if (others.Length == 0) return;
        var heading = Ui.Text(Loc.T("test.earlier"), bold: true);
        heading.Margin = new(0, 0, 0, 6);
        Earlier.Children.Add(heading);
        foreach (var test in others)
        {
            var open = Ui.Button(Loc.T("system.open"), (_, _) => { _test = test; ShowTest(); });
            open.HorizontalAlignment = HorizontalAlignment.Right;
            var row = Ui.Cells(TestWidths, Ui.Text(HistoryView.When(test.Runs[0].Run.RecordedUtc)), Ui.Text(TestText.Change(test.Change)), Ui.Text(TestText.Title(test)), open);
            row.MinHeight = 30;
            Earlier.Children.Add(Ui.Line());
            Earlier.Children.Add(row);
        }
    }

    private void OnChangeChosen(object sender, SelectionChangedEventArgs e)
    {
        if (!_filling && ChangeBox.SelectedIndex >= 0) _test = _test with { Change = ChangeTest.Changes[ChangeBox.SelectedIndex] };
    }

    private void OnNewClick(object sender, RoutedEventArgs e)
    {
        _test = New(_test.Change);
        ShowTest();
    }

    private void OnRecordClick(object sender, RoutedEventArgs e) => Record();

    /// <param name="unfinished">Two runs before the end of the second part. One run had to be repeated.</param>
    internal void ShowPreview(bool unfinished)
    {
        Show(Sample(unfinished));
        RecordButton.IsEnabled = true;
    }

    /// <summary>A test of another port that helped, and an older one of the power settings that did not.</summary>
    internal static IReadOnlyList<RunSummary> Sample(bool unfinished = false)
    {
        static RunSummary Run(string change, int minute, TestPhase phase, int late, int day, bool atCpu = false)
        {
            var data = PreviewRenderer.BuildShowcase(seed: 20 + minute, late: late, label: "live-10s", createdUtc: new DateTimeOffset(2026, 12, day, 17, 20, 0, TimeSpan.Zero).AddMinutes(minute));
            return RunStore.Summarize($"{change}-{minute}.plab", data with
            {
                Metadata = data.Metadata with { Test = new(change, phase, change), UsbRoute = atCpu ? ["CPU", "USB 3.10"] : data.Metadata.UsbRoute },
            });
        }

        // With three to five late reports, one of them falls in a pause and does not count.
        int[] late = [12, 14, 11, 2, 4, 1, 13, 12, 15], same = [4, 5, 4, 5, 4, 4, 5, 4, 5];
        var port = late.Take(unfinished ? 4 : 9).Select((n, i) => Run("Port", i < 3 ? i : i + 1, (TestPhase)(i / 3), n, 30, atCpu: i / 3 == 1)).ToList();
        if (unfinished)
        {
            var slow = Run("Port", 3, TestPhase.Changed, 2, 30, atCpu: true);
            port.Add(slow with { Flags = RunIssue.SlowHand, Score = slow.Score with { Status = ScoreStatus.Limited } });
        }

        return [.. port, .. same.Select((n, i) => Run("Power", i, (TestPhase)(i / 3), n, 28))];
    }
}
