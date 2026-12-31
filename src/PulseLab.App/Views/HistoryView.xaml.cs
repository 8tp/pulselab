using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PulseLab.Core;

namespace PulseLab.App.Views;

/// <summary>Saved runs in Documents\PulseLab, newest first.</summary>
public partial class HistoryView : UserControl
{
    private sealed record RunRow(string When, string Mouse, string Route, string Target, string Load, string Score, string Rate, string Median, string P99, string Late, string Buffered, string Path);

    private readonly HistoryReader _history = new();

    public event Action<string>? RunOpenRequested;

    public HistoryView()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => { if (!IsVisible) _history.Cancel(); };
    }

    /// <summary>The same short, sortable form in every language.</summary>
    internal static string When(DateTimeOffset time) => time.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    public async void Refresh()
    {
        try
        {
            Show(await _history.Read(this, MouseView.DataDirectory), Loc.T("history.empty"));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Show([], Loc.T("history.couldNotReadSavedRuns") + ex.Message);
        }
    }

    internal void ShowPreview()
    {
        var runs = Enumerable.Range(0, 9).Select(i =>
        {
            var data = PreviewRenderer.BuildShowcase(seed: 3 + i, late: "505142103"[i] - '0', deviceName: i % 3 == 2 ? "Sample mouse B" : PreviewRenderer.SampleMouse,
                load: i > 5 ? RunStore.Loads[2] : null, createdUtc: new DateTimeOffset(2026, 12, 29, 17, 42, 0, TimeSpan.Zero).AddMinutes(-97 * i));
            // The middle runs were made after the mouse moved to a port at the CPU.
            if (i is > 2 and < 6) data = data with { Metadata = data.Metadata with { UsbRoute = ["CPU", "USB 3.10"] } };
            return RunStore.Summarize($"run-{i}.plab", data) with { Synthetic = false };
        }).ToArray();
        Show(runs, "");
        RunsList.SelectedIndex = 0;
        Status.Text = Loc.T("timing.preview");
    }

    private void Show(IReadOnlyList<RunSummary> runs, string empty)
    {
        var culture = Loc.CurrentCulture;
        RunsList.ItemsSource = runs.Select(run =>
        {
            var m = run.Metrics;
            bool any = m.IntervalCount > 0;
            bool micro = m.PeriodMs <= 2.5;
            string Interval(double ms) => !any ? "—" : micro ? (ms * 1000).ToString("#,0.0", culture) + " µs" : ms.ToString("0.000", culture) + " ms";
            return new RunRow(When(run.RecordedUtc), SheetView.MouseName(run.Metadata) + (run.Synthetic ? $" ({Loc.T("compare.synthetic")})" : ""), Way(run.Metadata),
                run.Metadata.TargetRateHz is double hz ? hz.ToString("#,0", culture) + " Hz" : Loc.T("mouse.autoRate"), ResultText.Load(run.Load), run.Score.Text(culture) + (Unsure(run) ? " *" : ""),
                any ? m.ReportRateHz.ToString("#,0", culture) + " Hz" : "—", Interval(m.MedianMs), Interval(m.P99Ms),
                m.LateMovingCount.ToString("#,0", culture), (m.BufferedShare * 100).ToString("0.00", culture) + " %", run.Path);
        }).ToArray();
        RunsList.Visibility = runs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Visibility = runs.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        EmptyText.Text = empty;
        Status.Text = MouseView.Short(MouseView.DataDirectory) + (runs.Any(Unsure) ? $"     * {Loc.T("score.limited")}" : "");
        Status.ToolTip = MouseView.DataDirectory;
    }

    private static bool Unsure(RunSummary run) => run.Score.Status == ScoreStatus.Limited;

    /// <summary>The way without what goes without saying: everything behind the chipset also goes through the CPU.</summary>
    private static string Way(TraceMetadata data)
    {
        string way = ResultText.Route(data) ?? "—", start = "CPU › " + Loc.T("usb.chipset") + " › ";
        return way.StartsWith(start, StringComparison.Ordinal) ? way["CPU › ".Length..] : way;
    }

    private void OpenSelected()
    {
        if (RunsList.SelectedItem is RunRow run) RunOpenRequested?.Invoke(run.Path);
    }

    /// <summary>A trace from somewhere else, for example one that another person sent.</summary>
    public void OpenFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = Loc.T("mouse.openAPulselabTrace"),
            Filter = "PulseLab (*.plab)|*.plab|*.*|*.*",
            InitialDirectory = Directory.Exists(MouseView.DataDirectory) ? MouseView.DataDirectory : null,
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) RunOpenRequested?.Invoke(dialog.FileName);
    }

    private void OnOpenFileClick(object sender, RoutedEventArgs e) => OpenFile();
    private void OnSelected(object sender, SelectionChangedEventArgs e) => OpenButton.IsEnabled = RunsList.SelectedItem != null;
    private void OnOpenClick(object sender, RoutedEventArgs e) => OpenSelected();

    private void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Ui.OnRow(sender, e)) OpenSelected();
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => Refresh();

    private void OnRowKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OpenSelected();
    }

    private void OnFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(MouseView.DataDirectory);
            Process.Start(new ProcessStartInfo(MouseView.DataDirectory) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Status.Text = ex.Message;
        }
    }
}
