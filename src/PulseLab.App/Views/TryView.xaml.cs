using System.IO;
using System.Windows;
using System.Windows.Controls;
using PulseLab.Core;
using PulseLab.Windows.System;

namespace PulseLab.App.Views;

/// <summary>
/// What can be done about late reports, from harmless to risky, with what PulseLab found on this PC beside it.
/// The page changes nothing itself. It opens the page that does.
/// </summary>
public partial class TryView : UserControl
{
    private enum Step { Repeat, Wireless, Port, Power, Drivers, Interrupts, Bios, Sleep }

    private const int ShownRuns = 5;
    private static readonly double[] Widths = [26, 0, 540, 140];

    private readonly UsbWatch _usb = new();
    private readonly HistoryReader _history = new();
    private readonly Dictionary<Step, TextBlock> _found = [];
    private readonly Dictionary<Step, string> _tested = [];
    private readonly Dictionary<Step, (string Text, bool Dim)> _said = [];
    private string? _run;
    private int _turn;

    internal event Action<AppPage>? PageRequested;

    public TryView()
    {
        InitializeComponent();
        _usb.Changed += ShowPort;
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) _usb.Start(this);
            else
            {
                _usb.Stop();
                _history.Cancel();
            }
        };
    }

    /// <param name="run">The run that the reader is looking at. Without one, the newest counts.</param>
    public async void Refresh(string? run)
    {
        _run = run;
        int turn = ++_turn;
        Build();
        ShowPort();
        Say(Step.Bios, BiosInfo.Read().ToString());
        ShowDrivers(InterruptsView.Saved());
        ShowPower();
        try
        {
            var devices = await Task.Run(AffinityService.ListDevices);
            if (turn == _turn) ShowInterrupts(devices);
        }
        catch (Exception ex)
        {
            AppLog.Write("USB controllers", ex);
        }

        if (turn != _turn) return;
        try
        {
            var all = await _history.Read(this, MouseView.DataDirectory);
            if (turn == _turn) ShowRuns(all);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            AppLog.Write("Runs for the advice", ex);
        }
    }

    // ---- The list ----

    private void Build()
    {
        Steps.Children.Clear();
        _found.Clear();
        _tested.Clear();
        _said.Clear();
        RunText.Text = Loc.T("nav.try");
        ListInfo.ToolTip = Loc.T("try.tip", Loc.T("nav.test"));
        string idle = ResultText.Load(RunStore.Loads[0]), gaming = ResultText.Load(RunStore.Loads[2]);
        Heading(Loc.T("try.first"));
        Add(Step.Repeat, Loc.T("try.repeat"), Loc.T("try.repeat.tip"), Loc.T("tab.timing"), AppPage.Timing);
        Add(Step.Wireless, Loc.T("try.wireless"), Loc.T("try.wireless.tip"));
        Add(Step.Port, Loc.T("try.port"), Loc.T("try.port.tip"), Loc.T("nav.usb"), AppPage.Usb);
        Heading("Windows");
        Add(Step.Power, Loc.T("try.power"), Loc.T("try.power.tip", Loc.T("system.all")), Loc.T("nav.power"), AppPage.Power);
        Add(Step.Drivers, Loc.T("try.drivers"), Loc.T("try.drivers.tip"), Loc.T("nav.interrupts"), AppPage.Interrupts);
        Add(Step.Interrupts, Loc.T("try.interrupts"), Loc.T("try.interrupts.tip"), Loc.T("nav.interrupts"), AppPage.Interrupts);
        Heading("BIOS");
        Add(Step.Bios, Loc.T("try.bios"), Loc.T("try.bios.tip"));
        Add(Step.Sleep, Loc.T("try.sleep"), Loc.T("try.sleep.tip", idle, gaming), Loc.T("tab.timing"), AppPage.Timing);
        Say(Step.Sleep, Loc.T("try.sleep.need", idle, gaming), dim: true);

        var keep = new DockPanel { LastChildFill = false, Margin = new(0, 22, 0, 0) };
        keep.Children.Add(Ui.Text(Loc.T("try.keep")));
        keep.Children.Add(Ui.Info(Loc.T("try.keep.tip")));
        Steps.Children.Add(keep);
    }

    private void Heading(string text)
    {
        var heading = Ui.Text(text, bold: true);
        heading.Margin = new(0, Steps.Children.Count == 0 ? 4 : 22, 0, 6);
        Steps.Children.Add(heading);
    }

    private void Add(Step step, string name, string tip, string? page = null, AppPage target = default)
    {
        var label = new DockPanel { LastChildFill = false };
        label.Children.Add(Ui.Text(name));
        label.Children.Add(Ui.Info(tip));
        var open = page == null ? null : Ui.Button(page, (_, _) => PageRequested?.Invoke(target));
        if (open != null) open.HorizontalAlignment = HorizontalAlignment.Right;
        var row = Ui.Cells(Widths, Ui.Text(((int)step + 1).ToString(Loc.CurrentCulture), "Dim"), label, _found[step] = Ui.Text("", wrap: true), open);
        _found[step].Margin = new(0, 6, 12, 6);
        row.MinHeight = 32;
        Steps.Children.Add(Ui.Line());
        Steps.Children.Add(row);
        Say(step, "");
    }

    /// <param name="dim">There is nothing to do here, or nothing is known yet.</param>
    private void Say(Step step, string text, bool dim = false)
    {
        if (!_found.TryGetValue(step, out var cell)) return;
        _said[step] = (text, dim);
        cell.Text = string.Join("\n", new[] { text, _tested.GetValueOrDefault(step, "") }.Where(line => line.Length > 0));
        cell.SetResourceReference(TextBlock.ForegroundProperty, dim ? "DimBrush" : "TextBrush");
    }

    // ---- What was found ----

    /// <summary>The newest finished test of each change, with the mouse that the page is about.</summary>
    private void ShowTests(IReadOnlyList<RunSummary> all, string mouse)
    {
        _tested.Clear();
        foreach (var test in ChangeTest.Finished(all, mouse).DistinctBy(t => t.Change))
        {
            Step? step = test.Change switch
            {
                "Receiver" => Step.Wireless,
                "Port" => Step.Port,
                "Power" => Step.Power,
                "Driver" => Step.Drivers,
                "Interrupts" => Step.Interrupts,
                "Bios" => Step.Bios,
                _ => null,
            };
            if (step is not { } tested) continue;
            _tested[tested] = $"{HistoryView.When(test.Runs[^1].Run.RecordedUtc)[..10]}: {TestText.Title(test)}";
        }

        foreach (var (step, (text, dim)) in _said.ToArray()) Say(step, text, dim);
    }

    private void ShowRuns(IReadOnlyList<RunSummary> all)
    {
        var current = all.FirstOrDefault(r => r.Path.Equals(_run, StringComparison.OrdinalIgnoreCase))
            ?? all.Where(r => !r.Synthetic).MaxBy(r => r.RecordedUtc);
        if (current == null)
        {
            Say(Step.Repeat, Loc.T("history.empty"), dim: true);
            return;
        }

        ShowTests(all, current.DeviceName);
        RunText.Text = $"{current.DeviceName}, {HistoryView.When(current.RecordedUtc)}";
        string Late(IEnumerable<string> numbers) => $"{Loc.T("result.late")}: {string.Join(", ", numbers)}";
        var same = RunStore.Matching(current, all).Comparable;
        if (same.Count > 0) Say(Step.Repeat, Late(same.Take(ShownRuns).Select(r => r.Metrics.LateMovingCount.ToString("#,0", Loc.CurrentCulture))));
        var loads = RunStore.LateByLoad(current, all);
        if (loads.Count > 1) Say(Step.Sleep, Late(loads.Select(l => $"{ResultText.Load(l.Load)} {l.Late.ToString("#,0.#", Loc.CurrentCulture)}")));
    }

    private void ShowPort()
    {
        if (_usb.Now is not { } now) return;
        var advice = UsbChain.Advise(now.Roots, _usb.Mouse?.Node);
        if (advice.Count == 0) Say(Step.Port, Loc.T(_usb.Mouse != null ? "usb.notUsb" : "usb.find"), dim: true);
        else Say(Step.Port, UsbMapView.Words(advice[0]).Title, dim: advice[0].Kind == UsbAdviceKind.Good);
    }

    private void ShowPower()
    {
        try
        {
            ShowPower(new PowerService().ReadAll());
        }
        catch (Exception ex)
        {
            AppLog.Write("Power settings for the advice", ex);
        }
    }

    private void ShowPower(IReadOnlyList<PowerSettingStatus> settings)
    {
        var open = settings.Where(s => !PowerView.Done(s)).Select(s => $"{PowerView.SettingName(s)}:\u00A0{PowerView.Current(s)}").ToArray();
        if (settings.Count == 0) return;
        Say(Step.Power, open.Length == 0 ? Loc.T("usb.good") : string.Join(", ", open), dim: open.Length == 0);
    }

    private void ShowDrivers(InterruptReport? report)
    {
        if (report is not { SchemaVersion: >= 2 })
        {
            Say(Step.Drivers, Loc.T("system.none"), dim: true);
            return;
        }

        var busy = report.Drivers.Where(d => InterruptAnalysis.AboveThresholds(d, report.UsbStackDriversSeen))
            .Select(d => $"{d.Driver} {(d.ShareOfTotal * 100).ToString("0", Loc.CurrentCulture)} %").ToArray();
        Say(Step.Drivers, busy.Length == 0 ? Loc.T("irq.below") : string.Join(", ", busy), dim: busy.Length == 0);
    }

    private void ShowInterrupts(IReadOnlyList<AffinityDevice> devices)
    {
        var policies = devices.Where(d => d.Kind == UsbNodeKind.Controller).Select(InterruptsView.PolicyText).Distinct().ToArray();
        Say(Step.Interrupts, string.Join("; ", policies), dim: true);
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        _usb.Refresh();
        Refresh(_run);
    }

    internal void ShowPreview()
    {
        Build();
        var usb = PreviewRenderer.SampleUsb();
        _usb.ShowPreview(usb, usb.Mice[0]);
        ShowPower(PowerView.Sample());
        ShowDrivers(InterruptsView.Sample());
        ShowInterrupts([InterruptsView.SampleController]);
        Say(Step.Bios, new BiosInfo("Sample board", "1.20", new(2024, 5, 14)).ToString());
        RunSummary Run(string name, int late, int day, string? load = null) => RunStore.Summarize(name, PreviewRenderer.BuildShowcase(seed: day, load: load, late: late,
            label: "live-10s", createdUtc: new DateTimeOffset(2026, 12, day, 17, 42, 10, TimeSpan.Zero)));
        ShowRuns([Run("a", 13, 29), Run("b", 12, 28), Run("c", 14, 27), Run("d", 11, 26, RunStore.Loads[2])]);
        ShowTests(TestView.Sample(), PreviewRenderer.SampleMouse);
    }
}
