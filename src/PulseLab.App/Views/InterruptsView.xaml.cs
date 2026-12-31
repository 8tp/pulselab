using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using PulseLab.Core;
using PulseLab.Windows.System;

namespace PulseLab.App.Views;

/// <summary>Time that drivers spend in DPCs and ISRs, by driver and by CPU, and the CPU layout of the USB controllers.</summary>
public partial class InterruptsView : UserControl
{
    private sealed record DriverRow(string Name, string Total, string Share, string Longest, string Dpc, string Isr);
    private sealed record CpuRow(string Name, string Total, string Dpc, string Isr);

    private readonly HashSet<int> _selectedCpus = new();
    private readonly List<AffinityDevice> _devices = [];
    private AffinityDevice? _editing;
    private InterruptReport? _report;
    private bool _measuring;
    private int _listing;

    /// <summary>A trace is being recorded, or Windows is asking for permission. Tracing costs CPU time, so nothing else may be measured meanwhile.</summary>
    public bool IsBusy => _measuring;

    internal static string PolicyText(AffinityDevice device)
    {
        string name = device.Policy switch
        {
            null or 0 => Loc.T("system.default"),
            4 when device.Mask > 0 => "CPU " + string.Join(", ", Enumerable.Range(0, 64).Where(i => ((device.Mask.Value >> i) & 1) != 0)),
            4 => Loc.T("irq.missing"),
            1 or 2 or 3 or 5 => Loc.T("irq.policy" + device.Policy),
            _ => "DevicePolicy " + device.Policy,
        };
        return device.Policy != 4 && device.Mask.HasValue ? name + ", " + Loc.T("irq.inactive") : name;
    }

    public InterruptsView()
    {
        InitializeComponent();
    }

    public static string ReportDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PulseLab", "interrupts");

    public static string ReportPath => Path.Combine(ReportDirectory, "last.json");

    /// <summary>The last recording, or null when there is none that this version can read.</summary>
    internal static InterruptReport? Saved()
    {
        if (!File.Exists(ReportPath)) return null;
        try
        {
            return InterruptReportJson.Deserialize(File.ReadAllText(ReportPath));
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null; // damaged, or from another version
        }
    }

    internal static AffinityDevice SampleController => new("PCI", "USB 3.2 xHCI controller", UsbNodeKind.Controller, null, null, "Windows default");

    internal void ShowPreview()
    {
        _report = Sample();
        ShowDevices([SampleController]);
        ShowReport();
        Status.Text = Loc.T("timing.preview");
    }

    internal static InterruptReport Sample()
    {
        // How often, how long and on which processors. Made up, but shaped like an idle PC with a busy network driver.
        (string Driver, int Count, int Ticks, int[] Cpus)[] drivers =
        [
            ("ndis.sys", 2600, 1450, [0, 0, 0, 2]), ("USBXHCI.SYS", 9000, 62, [2, 2, 4]), ("dxgkrnl.sys", 1900, 110, [0, 4, 6]),
            ("storport.sys", 700, 160, [1, 3, 5]), ("Wdf01000.sys", 1200, 48, [2, 4]), ("ntoskrnl.exe", 2400, 21, [0, 1, 2, 3, 4, 5, 6, 7]),
        ];
        var random = new Random(4);
        var samples = drivers.SelectMany((d, n) => Enumerable.Range(0, d.Count).Select(i => new InterruptSample(d.Cpus[random.Next(d.Cpus.Length)],
            (int)(d.Ticks * (.6 + random.NextDouble() * random.NextDouble() * 2.6)),
            i % 3 == 0 ? InterruptEventKind.Isr : InterruptEventKind.Dpc, (ulong)(n + 1), d.Driver))).ToArray();
        return InterruptAnalysis.Build(samples, 10000000, 10, 8);
    }

    public async void Refresh()
    {
        _report ??= Saved();
        ShowReport();
        int listing = ++_listing;
        IReadOnlyList<AffinityDevice> devices;
        try
        {
            devices = await Task.Run(AffinityService.ListDevices);
        }
        catch (Exception ex)
        {
            AppLog.Write("USB controllers", ex);
            devices = [];
        }

        if (listing != _listing) return;
        ShowDevices(devices);
        ShowPrefill();
        // The choice in an open editor stays, unless its controller is gone.
        if (_editing != null && devices.All(d => d.InstanceId != _editing.InstanceId)) CloseEditor();
    }

    private void ShowDevices(IReadOnlyList<AffinityDevice> devices)
    {
        UndoButton.IsEnabled = AffinityService.CanRestore;
        LayoutInfo.ToolTip = Loc.T("system.layoutHelp") + "\n\n" + Loc.T("interruptsTip.policyIsReadFromHklm");
        _devices.Clear();
        _devices.AddRange(devices);
        DevicesPanel.Children.Clear();
        // Hubs and devices matter here only if something has already given them a policy of their own.
        var shown = devices.Where(d => d.Kind == UsbNodeKind.Controller || d.PolicyText != "Windows default").ToList();
        if (shown.Count == 0) DevicesPanel.Children.Add(Ui.Text(Loc.T("interrupts.noUsbControllersHubsOr"), "Dim"));
        foreach (var device in shown)
        {
            var name = Ui.Text(device.Name);
            name.ToolTip = device.InstanceId + (string.IsNullOrEmpty(device.Service) ? "" : "\n" + device.Service);
            var edit = device.Kind == UsbNodeKind.Controller && Environment.ProcessorCount <= 64
                ? Ui.Button(Loc.T("system.edit"), (_, _) => BeginEdit(device)) : null;
            if (edit != null) edit.HorizontalAlignment = HorizontalAlignment.Right;
            var row = Ui.Cells([0, 260, 150], name, Ui.Text(PolicyText(device)), edit);
            row.Height = 32;
            DevicesPanel.Children.Add(Ui.Line());
            DevicesPanel.Children.Add(row);
        }
    }

    // ---- Measurement ----

    private async void OnMeasureClick(object sender, RoutedEventArgs e)
    {
        if (_measuring)
        {
            return;
        }

        _measuring = true;
        MeasureButton.IsEnabled = false;
        ShowStatus();
        string? failure = null;
        try
        {
            var reply = await ElevatedMeasurement.DriversAsync();
            if (reply is { Success: true, Value: { } report })
            {
                _report = report;
                Save(report);
            }
            else failure = Problem(reply.Code, reply.Error, "irq.failed");
        }
        catch (Exception ex)
        {
            AppLog.Write("Driver measurement", ex);
            failure = Loc.T("interrupts.couldNotReadTheMeasurement") + ex.Message;
        }
        finally
        {
            _measuring = false;
            MeasureButton.IsEnabled = true;
        }

        ShowReport();
        if (failure != null) Status.Text = failure;
    }

    /// <summary>What went wrong in an elevated measurement, in the words of Windows where there are any.</summary>
    internal static string Problem(int code, string? error, string title) => code switch
    {
        HelperReply<string>.Cancelled => Loc.T("interrupts.measurementCancelledAtTheAdministrator"),
        5 => Loc.T("interrupts.measurementNeedsAdministratorRights"),
        _ => Loc.T(title) + $" ({code}) " + error,
    };

    private static void Save(InterruptReport report)
    {
        try
        {
            Directory.CreateDirectory(ReportDirectory);
            string complete = ReportPath + ".tmp";
            File.WriteAllText(complete, InterruptReportJson.Serialize(report));
            File.Move(complete, ReportPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write("Driver measurement not saved", ex); // It stays on the page until PulseLab closes.
        }
    }

    private void ShowStatus()
    {
        var culture = Loc.CurrentCulture;
        if (_measuring) Status.Text = Loc.T("system.measureHelp");
        else if (_report is not { SchemaVersion: >= 2 } report) Status.Text = Loc.T("system.none");
        else
        {
            double core = report.DurationSeconds > 0 ? report.TotalMs / (report.DurationSeconds * 10) : 0;
            Status.Text = string.Join("     ", HistoryView.When(report.CollectedUtc), report.DurationSeconds.ToString("0.0", culture) + " s",
                $"{Loc.T("irq.core")}: {core.ToString("0.0", culture)} %", $"{Loc.T("irq.lost")}: {InterruptText.Lost(report.EventsLost, report.BuffersLost)}");
        }
    }

    private void ShowReport()
    {
        ShowStatus();
        var culture = Loc.CurrentCulture;
        string Ms(double ms, string format = "#,0.0") => ms.ToString(format, culture) + " ms";
        string Count(long n) => n.ToString("#,0", culture);

        var report = _report is { SchemaVersion: >= 2 } ? _report : null;
        Prompt.Visibility = report == null ? Visibility.Visible : Visibility.Collapsed;
        Drivers.Visibility = Cpus.Visibility = QuietRow.Visibility = report == null ? Visibility.Collapsed : Visibility.Visible;
        Prompt.Text = Loc.T(_report == null ? "irq.prompt" : "irq.old");
        Findings.Children.Clear();
        if (report == null) return;

        // The tables already name the busiest driver and CPU, so only problems get a line of their own.
        foreach (var finding in InterruptText.Findings(report).Where(f => f.Level is InterruptFindingLevel.Warn or InterruptFindingLevel.Bad))
        {
            var line = new DockPanel { LastChildFill = false, Margin = new(0, 0, 0, 2) };
            line.Children.Add(Ui.Text(finding.Title, "Bad"));
            line.Children.Add(Ui.Info(finding.Detail));
            Findings.Children.Add(line);
        }

        Drivers.ItemsSource = report.Drivers.Select(d => new DriverRow(d.Driver, Ms(d.TotalMs), (d.ShareOfTotal * 100).ToString("0.0", culture) + " %",
            Ms(d.MaxMs, "0.000"), Count(d.DpcCount), Count(d.IsrCount))).ToArray();
        Cpus.ItemsSource = report.Cpus.OrderByDescending(static c => c.TotalMs).ThenBy(static c => c.Cpu)
            .Select(c => new CpuRow(c.Cpu.ToString(culture), Ms(c.TotalMs), Ms(c.DpcMs), Ms(c.IsrMs))).ToArray();

        var quiet = report.Suggestion?.SuggestedCpus ?? [];
        QuietText.Text = $"{Loc.T("irq.quiet")}: {(quiet.Count == 0 ? "—" : string.Join(", ", quiet))}";
        ShowPrefill();
    }

    /// <summary>Only for a complete measurement that saw USB, on a PC with one controller to use it for.</summary>
    private void ShowPrefill() => PrefillButton.Visibility = _report is { UsbStackDriversSeen.Count: > 0, EventsLost: 0, BuffersLost: 0, Truncated: false, Suggestion.SuggestedCpus.Count: > 0 } &&
        Environment.ProcessorCount <= 64 && _devices.Count(d => d.Kind == UsbNodeKind.Controller) == 1 ? Visibility.Visible : Visibility.Collapsed;

    // ---- Layout editor ----

    private void OnPrefillClick(object sender, RoutedEventArgs e)
    {
        if (_report?.Suggestion is not { } suggestion || _devices.FirstOrDefault(d => d.Kind == UsbNodeKind.Controller) is not { } controller) return;
        BeginEdit(controller);
        _selectedCpus.Clear();
        _selectedCpus.UnionWith(suggestion.SuggestedCpus.Where(cpu => cpu >= 0 && cpu < Math.Min(Environment.ProcessorCount, 64)));
        BuildCpuButtons();
    }

    private void BeginEdit(AffinityDevice device)
    {
        _editing = device;
        _selectedCpus.Clear();
        if (device.Policy == AffinityService.PolicyTargetSpecific && device.Mask is ulong mask)
        {
            int count = Math.Min(Environment.ProcessorCount, 64);
            for (int cpu = 0; cpu < count; cpu++)
            {
                if ((mask & (1UL << cpu)) != 0)
                {
                    _selectedCpus.Add(cpu);
                }
            }
        }

        EditorTitle.Text = device.Name;
        Editor.Visibility = Visibility.Visible;
        BuildCpuButtons();
    }

    private void CloseEditor()
    {
        Editor.Visibility = Visibility.Collapsed;
        _editing = null;
    }

    private void BuildCpuButtons()
    {
        CpuPanel.Children.Clear();
        for (int cpu = 0; cpu < Math.Min(Environment.ProcessorCount, 64); cpu++)
        {
            int index = cpu;
            var button = new Button
            {
                Content = cpu.ToString(Loc.CurrentCulture),
                Style = (Style)FindResource(_selectedCpus.Contains(cpu) ? "Key" : "Flat"),
                Width = 38, Padding = default, Margin = new(0, 0, 4, 4),
            };
            System.Windows.Automation.AutomationProperties.SetName(button, "CPU " + cpu);
            button.Click += (_, _) => ToggleCpu(index);
            CpuPanel.Children.Add(button);
        }
    }

    private void ToggleCpu(int cpu)
    {
        if (!_selectedCpus.Remove(cpu))
        {
            _selectedCpus.Add(cpu);
        }

        BuildCpuButtons();
    }

    private void OnWriteClick(object sender, RoutedEventArgs e) => WriteLayout(useDefault: false);

    private void OnDefaultClick(object sender, RoutedEventArgs e)
    {
        _selectedCpus.Clear();
        BuildCpuButtons();
        WriteLayout(useDefault: true);
    }

    private void OnCancelEditClick(object sender, RoutedEventArgs e) => CloseEditor();

    private async void WriteLayout(bool useDefault)
    {
        if (_editing == null)
        {
            return;
        }

        ulong? mask = useDefault ? null : AffinityService.MaskFromCpus(_selectedCpus);
        var request = new AffinityRequest(_editing.InstanceId, mask is null ? 0u : AffinityService.PolicyTargetSpecific, mask);
        string target = mask == null ? Loc.T("system.default") : "CPU " + string.Join(", ", _selectedCpus.Order());
        if (_editing.Kind != UsbNodeKind.Controller || MessageBox.Show(Window.GetWindow(this),
            $"{Loc.T("layout.confirm")}\n{_editing.Name}\n{_editing.InstanceId}\n{target}\n\n{Loc.T("layout.restart")} {Loc.T("layout.first")}",
            "PulseLab", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (await ChangeLayout(() => AffinityService.ApplyAsync(request),
            $"{Loc.T("layout.saved")} {Loc.T("layout.restart")}\n\n{Loc.T("system.undo")}: PulseLab.exe --undo-assignment")) CloseEditor();
    }

    private async void OnUndoClick(object sender, RoutedEventArgs e) =>
        await ChangeLayout(AffinityService.RestoreAsync, Loc.T("layout.done") + " " + Loc.T("layout.restart"));

    /// <summary>The page waits while Windows asks for permission and the elevated helper works. The window does not.</summary>
    private async Task<bool> ChangeLayout(Func<Task<HelperReply<string>>> change, string done)
    {
        LayoutPane.IsEnabled = MeasureButton.IsEnabled = false;
        HelperReply<string> reply;
        try
        {
            reply = await change();
        }
        catch (Exception ex)
        {
            AppLog.Write("USB interrupt layout", ex);
            reply = new(-1, null, ex.Message);
        }

        LayoutPane.IsEnabled = MeasureButton.IsEnabled = true;
        if (reply.Success) MessageBox.Show(Window.GetWindow(this), done, "PulseLab", MessageBoxButton.OK, MessageBoxImage.Information);
        else if (reply.Code != HelperReply<string>.Cancelled)
        {
            string text = Loc.T("layout.failed", reply.Code, AffinityService.BackupRoot + @"\undo-log.txt");
            MessageBox.Show(Window.GetWindow(this), reply.Error == null ? text : reply.Error + "\n\n" + text, "PulseLab", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        Refresh();
        return reply.Success;
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => Refresh();
}
