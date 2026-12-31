using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using PulseLab.App.Controls;
using PulseLab.Core;
using PulseLab.Windows.Capture;
using PulseLab.Windows.Devices;
using PulseLab.Windows.System;

namespace PulseLab.App.Views;

public enum MouseMode { Timing, Buttons, UsbActivity }

/// <summary>The three pages that listen to a mouse: report timing, buttons and wheel, and USB activity. They share the toolbar with the mouse picker.</summary>
public partial class MouseView : UserControl
{
    private const double TestSeconds = 10.0;
    private const double CountdownSeconds = 3.0;
    /// <summary>Time for the page to be drawn before the recording starts.</summary>
    private const double SettleSeconds = 0.3;
    private static readonly double[] TargetRates = [125, 250, 500, 1000, 2000, 4000, 8000];

    private readonly Stopwatch _clock = new();
    private readonly List<long> _screenUpdateTicks = new((int)TestSeconds);
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly HistoryReader _history = new();
    private readonly UsbWatch _usb = new();

    private MouseCaptureSession? _session;
    private RecordingWindow? _recordingWindow;
    private DispatcherTimer? _timer;
    private ListedMouse? _chosen; // null follows the mouse in use
    private MouseMode _mode;
    private bool _loaded, _running, _recordingStarted, _timing;
    private int _openGeneration, _runDeviceIndex = -1, _secondsShown;
    private int _gc0Before, _gc1Before, _gc2Before;
    private long _allocBefore;
    private double? _runTargetRate;
    private string _runLoad = RunStore.DefaultLoad;
    private PcActivitySampler? _activity;
    private TestMark? _test; // while a run for a test is under way

    private TraceView? _view;
    private string? _path;
    private UsbTimingReport? _timingReport;
    private string? _timingPath;

    private sealed record MouseRow(string Name, string Rate, ListedMouse? Mouse)
    {
        public override string ToString() => Name; // for screen readers
    }

    public MouseView()
    {
        InitializeComponent();
        var picture = Glyph.Draw("Mouse", "TraceBrush");
        picture.Margin = new(0, 0, 6, 0);
        PickerFace.Children.Insert(0, picture);
        Result.RunOpenRequested += OpenTrace;
        Route.MapRequested += () => MapRequested?.Invoke();
        TimingChart.ViewChanged += (_, _) => TimingAll.Visibility = TimingChart.IsZoomed ? Visibility.Visible : Visibility.Collapsed;
        Result.TryRequested += () => TryRequested?.Invoke();
        _usb.Changed += OnUsbChanged;
        _usb.Moving += mouse => { if (Current?.SameDevice(mouse) == true) Route.Pulse(); };
        ButtonsPanel.MouseUsed += id =>
        {
            if (_session?.Devices.FirstOrDefault(d => d.Index == id) is { } device) _usb.Follow(device.Handle);
        };
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible)
            {
                _history.Cancel();
                PickerPopup.IsOpen = false;
                LeaveButtons();
            }
            else if (_loaded) Enter();
        };
        Loaded += OnLoaded;
        Unloaded += (_, _) => Shutdown();
        SetMode(MouseMode.Timing);
    }

    /// <summary>A stop on the way of the mouse was pressed.</summary>
    public event Action? MapRequested;

    public event Action? TryRequested;

    /// <summary>A run for a test is over, saved or not.</summary>
    public event Action? TestRunEnded;

    /// <summary>The mouse, its rate and the PC load that the next run would use.</summary>
    public string Setup => string.Join(", ", new[] { PickerName.Text, PickerRate.Text, ResultText.Load(_settings.PcLoad) }.Where(text => text.Length > 0));

    /// <summary>The file of the run on the Timing page, if there is one.</summary>
    public string? RunPath => _path;

    public static string DataDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PulseLab");

    /// <summary>How a path is shown on a page. The full one holds the name of the Windows user, and pages end up in screenshots.</summary>
    internal static string Short(string path)
    {
        foreach (var folder in new[] { Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.LocalApplicationData })
        {
            string root = Environment.GetFolderPath(folder);
            if (root.Length == 0 || !path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
            return (folder == Environment.SpecialFolder.MyDocuments ? "Documents" : "%LocalAppData%") + path[root.Length..];
        }

        return path;
    }

    /// <summary>A run or a USB recording is using the mouse.</summary>
    public bool IsBusy => _running || _timing;

    public void SetMode(MouseMode mode)
    {
        if (IsBusy) return;
        if (mode != MouseMode.Buttons) LeaveButtons();
        _mode = mode;
        Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
        Result.Visibility = RunOptions.Visibility = RateRow.Visibility = Show(mode == MouseMode.Timing);
        ButtonsPanel.Visibility = Show(mode == MouseMode.Buttons);
        TimingPanel.Visibility = TimingStart.Visibility = Show(mode == MouseMode.UsbActivity);
        // The System tabs take the left side of the toolbar.
        Route.HorizontalAlignment = mode == MouseMode.UsbActivity ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        if (mode == MouseMode.Buttons && _loaded && IsVisible) AttachButtons();
        ShowPicker();
        ShowStatus();
    }

    private void ShowStatus()
    {
        Status.Text = _mode switch
        {
            MouseMode.Buttons => Loc.T("lab.footer"),
            MouseMode.UsbActivity => TimingStatus(),
            _ => Facts(),
        };
        Status.ToolTip = _mode == MouseMode.Timing ? _path : _mode == MouseMode.UsbActivity ? _timingPath : null;
    }

    private void Say(string text)
    {
        Status.Text = text.Replace(Environment.NewLine, " ").Replace('\n', ' ');
        Status.ToolTip = text;
    }

    /// <summary>The plain facts of the open run, for the status bar.</summary>
    private string Facts()
    {
        if (_view is not { } view) return Loc.T("mouse.footer");
        var culture = Loc.CurrentCulture;
        var facts = new List<string>
        {
            SheetView.MouseName(view.Data.Metadata),
            $"{view.Metrics.ReportCount.ToString("#,0", culture)} {Loc.T("mouse.reports")}",
            $"{view.Data.OverflowCount.ToString("#,0", culture)} {Loc.T("status.lost")}",
        };
        if (view.Data.Metadata.Activity is { } during) facts.Add($"CPU {during.CpuBusyPercent.ToString("0", culture)} %");
        if (ResultText.Route(view.Data.Metadata) is { } route) facts.Add(route);
        facts.Add(_path == null ? Loc.T("mouse.liveCaptureNotSaved") : Path.GetFileName(_path));
        return string.Join("     ", facts);
    }

    public void RefreshLanguage()
    {
        FillOptions();
        ShowPicker();
        ButtonsPanel.RefreshLanguage();
        ShowTiming();
        Result.Show(_view);
        if (_view != null && _path != null) LoadComparison(_view, _path);
        ShowStatus();
    }

    /// <summary>Cancel any active run and release the capture thread.</summary>
    public void Shutdown()
    {
        CancelRunSilently();
        LeaveButtons();
        _usb.Stop();
    }

    private void FillOptions()
    {
        bool loaded = _loaded;
        _loaded = false;
        int target = Math.Max(0, TargetCombo.SelectedIndex);
        TargetCombo.ItemsSource = TargetRates.Select(r => r.ToString("0", Loc.CurrentCulture) + " Hz").Prepend(Loc.T("mouse.autoRate")).ToArray();
        TargetCombo.SelectedIndex = target; // Not saved: every launch starts on Auto.
        LoadCombo.ItemsSource = RunStore.Loads.Select(ResultText.Load).ToArray();
        LoadCombo.SelectedIndex = Math.Max(0, RunStore.Loads.ToList().IndexOf(_settings.PcLoad));
        _loaded = loaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_loaded)
        {
            FillOptions();
            try
            {
                _chosen = UsbNow.Remembered(_settings.DeviceIdentity);
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                AppLog.Write("Mouse list", ex);
            }

            _loaded = true;
        }

        if (IsVisible) Enter();
    }

    private void Enter()
    {
        if (_mode == MouseMode.Buttons) AttachButtons();
        else Listen();
    }

    // ---- The mouse ----

    /// <summary>The mouse shown in the toolbar.</summary>
    private ListedMouse? Current => _chosen ?? _usb.Mouse;

    /// <summary>Windows sends mouse reports to one window per program. While nothing is recorded, that is the toolbar, which follows the mouse in use.</summary>
    private void Listen()
    {
        if (_loaded && IsVisible && !IsBusy) _usb.Start(this, listen: _session == null);
        else _usb.Stop();
    }

    private void OnUsbChanged()
    {
        if (_chosen != null) _chosen = _usb.Now?.Find(_chosen) ?? _chosen;
        ShowPicker();
        // A mouse that is plugged in while this page is open is not in the session's list yet.
        if (_mode == MouseMode.Buttons && IsVisible && !ButtonsPanel.Testing && _usb.Now is { } now
            && (_session == null || !now.Mice.Select(m => m.Device.Handle).ToHashSet().SetEquals(_session.Devices.Select(d => d.Handle)))) AttachButtons();
    }

    private void ShowPicker()
    {
        var mouse = Current;
        var way = _usb.Now?.WayTo(mouse) ?? [];
        Route.Show(_mode == MouseMode.UsbActivity ? [] : way, mouse?.PollingHz);
        // One mouse can have several entries. Only a chosen entry needs its exact name.
        PickerName.Text = _usb.Now == null ? "" : mouse == null ? Loc.T("mouse.move") : _chosen == null && way.Count > 0 ? way[^1].Name : mouse.Name;
        bool declared = TargetCombo.SelectedIndex > 0 && _mode == MouseMode.Timing;
        PickerRate.Text = declared ? (string)TargetCombo.SelectedItem : Rate(mouse);
        PickerRate.SetResourceReference(TextBlock.ForegroundProperty, declared ? "TextBrush" : "DimBrush");
        PickerRate.Visibility = PickerRate.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        string help = Loc.T("mouseTip.whichMousePulselabListensTo");
        PickerButton.ToolTip = UsbChainMap.Details(way.Count > 0 ? way[^1] : null) is { } details ? details + "\n\n" + help : help;
        AutomationProperties.SetName(PickerButton, $"{Loc.T("mouse.device")}: {PickerName.Text} {PickerRate.Text}");
        AutomationProperties.SetHelpText(PickerButton, help);
        if (PickerPopup.IsOpen) FillMice();
    }

    private static string Rate(ListedMouse? mouse) => mouse?.PollingHz is int hz ? hz.ToString("#,0", Loc.CurrentCulture) + " Hz" : "";

    private void FillMice()
    {
        var marked = MouseList.SelectedItem is MouseRow row ? row.Mouse : _chosen;
        IEnumerable<ListedMouse> mice = _usb.Now?.Mice ?? [];
        if (_chosen != null && !mice.Contains(_chosen)) mice = mice.Append(_chosen); // unplugged
        var rows = mice.Select(m => new MouseRow(m.Name, Rate(m), m)).Prepend(new(Loc.T("mouse.autoDevice"), "", null)).ToArray();
        MouseList.ItemsSource = rows;
        MouseList.SelectedItem = rows.FirstOrDefault(r => r.Mouse?.Device.RawPath == marked?.Device.RawPath) ?? rows[0];
        InfoButton.IsEnabled = Current != null;
    }

    private void OnPickerClick(object sender, RoutedEventArgs e)
    {
        if (!IsBusy) PickerPopup.IsOpen = true;
    }

    private void OnPickerOpened(object? sender, EventArgs e)
    {
        PickerButton.IsHitTestVisible = false; // or the press that closes the list opens it again
        MouseList.SelectedItem = null;
        FillMice();
        MouseList.UpdateLayout();
        ((UIElement?)MouseList.ItemContainerGenerator.ContainerFromItem(MouseList.SelectedItem) ?? MouseList).Focus();
    }

    private void OnPickerClosed(object? sender, EventArgs e)
    {
        PickerButton.IsHitTestVisible = true;
        if (MouseList.SelectedItem is MouseRow row) Choose(row.Mouse);
    }

    private void OnMouseClicked(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(MouseList, (DependencyObject)e.OriginalSource) == null) return;
        PickerPopup.IsOpen = false;
        PickerButton.Focus();
    }

    private void OnPickerKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape) || e.Key == Key.Enter && !MouseList.IsKeyboardFocusWithin || TargetCombo.IsDropDownOpen) return;
        if (e.Key == Key.Escape) MouseList.SelectedItem = null; // keeps the choice as it was
        PickerPopup.IsOpen = false;
        PickerButton.Focus();
        e.Handled = true;
    }

    private void Choose(ListedMouse? mouse)
    {
        if (mouse?.Device.RawPath == _chosen?.Device.RawPath) return;
        _chosen = mouse;
        ShowPicker();
        if (_mode == MouseMode.Buttons && IsVisible) AttachButtons();
        if (_timingReport != null)
        {
            // The recording belongs to the previous choice.
            _timingReport = null;
            _timingPath = null;
            ShowTiming();
        }

        _settings.DeviceIdentity = mouse?.Identity;
        _settings.Save();
    }

    private void OnTargetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loaded) ShowPicker();
    }

    private void OnLoadChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loaded || LoadCombo.SelectedIndex < 0) return;
        _settings.PcLoad = RunStore.Loads[LoadCombo.SelectedIndex];
        _settings.Save();
    }

    private void OnInfoClick(object sender, RoutedEventArgs e)
    {
        PickerPopup.IsOpen = false;
        if (Current is not { } mouse || IsBusy) return;
        var window = new Window
        {
            Title = Loc.T("info.title"), Owner = Window.GetWindow(this), WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 560, Height = 520, MinWidth = 430, MinHeight = 380, ShowInTaskbar = false, UseLayoutRounding = true,
            FontFamily = (System.Windows.Media.FontFamily)FindResource("Ui"), FontSize = 13,
            Content = new ScrollViewer { Content = new MouseInfoView(mouse.Device), VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
        };
        window.SetResourceReference(BackgroundProperty, "PaneBrush");
        window.SetResourceReference(ForegroundProperty, "TextBrush");
        window.ShowDialog();
    }

    /// <summary>Always a new one, because a session lists the mice only when it starts.</summary>
    private MouseCaptureSession StartSession(bool forRun = false)
    {
        _usb.StopListening();
        Route.Rest();
        _session?.Dispose();
        _session = null;
        var session = new MouseCaptureSession(forRun);
        try
        {
            session.Start();
        }
        catch
        {
            session.Dispose();
            throw;
        }

        return _session = session;
    }

    private void EndSession()
    {
        _session?.Dispose();
        _session = null;
        Listen();
    }

    /// <summary>The number of the chosen mouse in this session: -1 for every mouse, null when it is not connected.</summary>
    private int? IndexIn(MouseCaptureSession session) => _chosen is not { } mouse ? -1
        : (session.Devices.FirstOrDefault(d => d.RawPath == mouse.Device.RawPath)
            ?? session.Devices.FirstOrDefault(d => mouse.Identity != null && UsbMapProbe.Identify(d).Identity == mouse.Identity))?.Index;

    private void AttachButtons()
    {
        ButtonsPanel.Detach();
        try
        {
            var session = StartSession();
            if (IndexIn(session) is int index)
            {
                ButtonsPanel.Attach(session, index, _chosen?.Identity ?? _chosen?.Device.RawPath);
                Listen();
                ShowStatus();
                return;
            }

            Say(Loc.T("mouse.unknown"));
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            Say(Loc.T("mouse.couldNotStartTheLive") + ex.Message);
        }

        EndSession();
    }

    private void LeaveButtons()
    {
        ButtonsPanel.Detach();
        if (!IsBusy) EndSession();
    }

    // ---- Traces ----

    private void ShowResult(TraceView view, string? path)
    {
        _view = view;
        _path = path;
        Result.Show(view);
        ExportButton.IsEnabled = true;
        ShowStatus();
    }

    private async void LoadComparison(TraceView view, string path)
    {
        try
        {
            var all = await _history.Read(this, Path.GetDirectoryName(path)!);
            if (_view != view || _running) return;
            var current = all.FirstOrDefault(r => r.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) ?? RunStore.Summarize(path, view.Data);
            Result.ShowRepeats(RunStore.Matching(current, all), path);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            AppLog.Write("Comparison unavailable", ex);
        }
    }

    public async void OpenTrace(string path)
    {
        int generation = ++_openGeneration;
        _history.Cancel();
        try
        {
            var view = await Task.Run(() => new TraceView(TraceFile.ReadFromFile(path)));
            if (generation != _openGeneration || IsBusy) return;
            ShowResult(view, path);
            LoadComparison(view, path);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Warn(Loc.T("mouse.couldNotReadThatTrace") + ex.Message);
        }
    }

    private void Warn(string text) => MessageBox.Show(Window.GetWindow(this), text, "PulseLab", MessageBoxButton.OK, MessageBoxImage.Warning);

    private string? AskPath(string title, string filter, string name)
    {
        var dialog = new SaveFileDialog { Title = title, Filter = filter, FileName = name };
        return dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FileName : null;
    }

    private static string Stamp => DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);

    private void OnExportClick(object sender, RoutedEventArgs e)
    {
        ExportButton.ContextMenu.PlacementTarget = ExportButton;
        ExportButton.ContextMenu.IsOpen = true;
    }

    private void OnExportReportClick(object sender, RoutedEventArgs e)
    {
        if (_view is not { } view || AskPath(Loc.T("mouse.exportReport"), "Markdown (*.md)|*.md", $"pulselab-report-{Stamp}.md") is not { } path) return;
        try
        {
            File.WriteAllText(path, RunReport.BuildMarkdown(view.Data, view.Metrics, view.Score, view.Flags, UpdateService.CurrentVersion));
            Say(Loc.T("mouse.reportSaved") + path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Warn(Loc.T("mouse.couldNotWriteTheReport") + ex.Message);
        }
    }

    private void OnExportAnonymisedClick(object sender, RoutedEventArgs e)
    {
        if (_view is not { } view || AskPath(Loc.T("mouse.exportAnonymous"), "PulseLab (*.plab)|*.plab", $"pulselab-anonymous-{Stamp}.plab") is not { } path) return;
        try
        {
            var data = TraceAnonymizer.Anonymize(view.Data);
            TraceFile.WriteToFile(path, data.Metadata, data.QpcFrequency, data.Events, data.CaptureDurationTicks, data.QueueErrors, data.DamagedReports, data.OverflowCount);
            Say(Loc.T("mouse.anonymisedTraceSaved") + path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Warn(Loc.T("mouse.couldNotWriteTheAnonymised") + ex.Message);
        }
    }

    private void OnSaveImageClick(object sender, RoutedEventArgs e)
    {
        if (_view is not { } view || AskPath(Loc.T("mouse.savePng"), "PNG (*.png)|*.png", $"pulselab-{Stamp}.png") is not { } path) return;
        try
        {
            SheetView.Save(SheetView.Render(view), path);
            Say(Loc.T("mouse.pngSaved") + path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Say(Loc.T("mouse.couldNotSavePng") + ex.Message);
        }
    }

    private void OnCopyImageClick(object sender, RoutedEventArgs e)
    {
        if (_view is not { } view) return;
        try
        {
            Clipboard.SetImage(SheetView.Render(view));
            Say(Loc.T("mouse.pngCopied"));
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Say(Loc.T("mouse.couldNotCopyPng") + ex.Message);
        }
    }

    // ---- Timing run ----

    private void OnRunClick(object sender, RoutedEventArgs e) => Run();

    public void Run() => Run(null, null);

    /// <param name="first">The run that this one is compared with. It decides rate and load. Null for the first run of a test.</param>
    internal void RunForTest(TestMark mark, TraceMetadata? first) => Run(mark, first);

    private void Run(TestMark? test, TraceMetadata? first)
    {
        if (IsBusy || _mode != MouseMode.Timing) return;
        _test = test;
        _history.Cancel();
        _openGeneration++;
        _runTargetRate = TargetCombo.SelectedIndex > 0 ? TargetRates[TargetCombo.SelectedIndex - 1] : null;
        _runLoad = _settings.PcLoad;
        if (first != null) (_runTargetRate, _runLoad) = (first.TargetRateHz, RunStore.LoadOf(first));

        try
        {
            var session = StartSession(forRun: true);
            // Another port can make a mouse a new one to Windows. A test then takes the mouse that moves, and checks its model afterwards.
            if ((IndexIn(session) ?? (first != null ? -1 : null)) is not int index)
            {
                EndSession();
                if (test == null) Say(Loc.T("mouse.unknown"));
                else Warn(Loc.T("mouse.unknown"));
                LeaveTest();
                return;
            }

            _runDeviceIndex = index;
            // Entering a no-GC region can itself force a full collection. Let any queued
            // reports arrive during the countdown before starting the measurement clock.
            session.PrepareRecording();
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            ShowCaptureError(ex);
            return;
        }

        _running = true;
        Listen();
        _recordingStarted = false;
        _activity = null;
        _clock.Restart();
        try
        {
            _recordingWindow = new RecordingWindow(CancelRunSilently);
            _recordingWindow.Show();
            _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(100) };
            _timer.Tick += OnTick;
            _timer.Start();
            _recordingWindow.ShowSeconds((int)CountdownSeconds);
        }
        catch
        {
            CancelRunSilently();
            throw;
        }
    }

    // Drawing can delay a report. While reports arrive, the page only shows whole seconds and the timer sleeps in between.
    private void OnTick(object? sender, EventArgs e)
    {
        if (!_running || _timer == null) return;
        double elapsed = _clock.Elapsed.TotalSeconds;
        if (_recordingStarted)
        {
            if (elapsed >= TestSeconds)
            {
                FinishRun();
                return;
            }

            int left = (int)Math.Ceiling(TestSeconds - elapsed);
            if (left != _secondsShown)
            {
                _secondsShown = left;
                _screenUpdateTicks.Add(Stopwatch.GetTimestamp());
                _recordingWindow?.ShowSeconds(left);
            }

            _timer.Interval = TimeSpan.FromSeconds(Math.Max(.001, Math.Floor(elapsed) + 1 - elapsed));
        }
        else if (elapsed >= CountdownSeconds + SettleSeconds) BeginRecording();
        else if (elapsed >= CountdownSeconds) _recordingWindow?.ShowRecording((int)TestSeconds);
        else _recordingWindow?.ShowSeconds((int)Math.Ceiling(CountdownSeconds - elapsed));
    }

    private void BeginRecording()
    {
        if (_session == null || _timer == null) return;
        try
        {
            _activity = PcActivitySampler.Start();
            AppLog.Write($"run start: noGc={_session.NoGcRegionActive} budgetMB={_session.NoGcBudgetBytes / 1048576} mode={System.Runtime.GCSettings.LatencyMode}");
            _gc0Before = GC.CollectionCount(0);
            _gc1Before = GC.CollectionCount(1);
            _gc2Before = GC.CollectionCount(2);
            _allocBefore = GC.GetTotalAllocatedBytes(false);
            _session.StartRecording(_runDeviceIndex);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            ShowCaptureError(ex);
            return;
        }

        _recordingStarted = true;
        _secondsShown = (int)TestSeconds;
        _screenUpdateTicks.Clear();
        _clock.Restart();
        _timer.Interval = TimeSpan.FromSeconds(1);
    }

    private void FinishRun()
    {
        SaveRun();
        LeaveTest();
    }

    /// <summary>Back to the page that asked for the run.</summary>
    private void LeaveTest()
    {
        if (_test == null) return;
        _test = null;
        TestRunEnded?.Invoke();
    }

    private void SaveRun()
    {
        if (!_running || !_recordingStarted || _session == null) return;
        StopTimer();
        // Exclude teardown and the immutable result copy from capture diagnostics.
        bool noGc = _session.NoGcRegionActive;
        int gc0 = GC.CollectionCount(0) - _gc0Before;
        int gc1 = GC.CollectionCount(1) - _gc1Before;
        int gc2 = GC.CollectionCount(2) - _gc2Before;
        long allocDelta = GC.GetTotalAllocatedBytes(false) - _allocBefore;
        CaptureResult result;
        try
        {
            result = _session.StopRecording();
        }
        catch (InvalidOperationException)
        {
            CancelRunSilently();
            return;
        }

        AppLog.Write(string.Create(CultureInfo.InvariantCulture,
            $"run stop: noGc={noGc} gc={gc0}/{gc1}/{gc2} allocMB={allocDelta / 1048576.0:0.0} events={result.Events.Count} unread={result.UnreadMessages}"));
        PcActivity? during = _activity?.Stop();
        _activity = null;
        CloseRecordingWindow();
        _running = false;
        _recordingStarted = false;
        EndSession();

        if (result.Events.Count > 0)
        {
            // Log update requests relative to trace time only after measurement has ended.
            long first = result.Events[0].Ticks;
            string offsets = string.Join(",", _screenUpdateTicks.Select(tick =>
                ((tick - first) * 1_000_000.0 / result.QpcFrequency).ToString("0", CultureInfo.InvariantCulture)));
            AppLog.Write($"run screen: updateOffsetsUs={offsets}");
        }

        var probe = DeliveryAnalysis.Run(result.Events, result.QpcFrequency, result.DurationTicks, result.QueueErrors, result.DamagedReports);
        // Without a report nobody knows which of several mice was meant.
        int? measured = _runDeviceIndex >= 0 ? _runDeviceIndex : probe.ReportCount > 0 ? probe.PrimaryDeviceId : null;
        if (measured is int id ? result.Unplugged.Contains(id) : result.Unplugged.Count > 0)
        {
            Warn(Loc.T("mouse.unplugged"));
            return;
        }

        var device = result.Devices.FirstOrDefault(d => d.Index == measured);
        var hardware = UsbMapProbe.Describe(device);
        var usb = _usb.Now?.Mice.FirstOrDefault(m => m.Device.RawPath == device?.RawPath);
        var metadata = new TraceMetadata
        {
            DeviceIdentity = hardware.Identity,
            UsbRevision = hardware.Revision,
            UsbBcdDevice = hardware.BcdDevice,
            HidVersion = hardware.HidVersion,
            HidProduct = hardware.HidProduct,
            UsbRoute = Way(usb),
            PortRateHz = usb?.PollingHz,
            DeviceName = device?.DisplayName ?? "All mice",
            DeviceId = measured ?? 0,
            TargetRateHz = _runTargetRate,
            Label = "live-10s",
            AppVersion = UpdateService.CurrentVersion,
            CreatedUtc = DateTimeOffset.UtcNow,
            Load = _runLoad,
            ScoreVersion = Scoring.TimingVersion,
            Test = _test,
            Activity = during,
        };

        if (SaveTrace(result, metadata, out TraceData? data) is not { } path || data == null)
        {
            ShowResult(new TraceView(new TraceData
            {
                Metadata = metadata,
                QpcFrequency = result.QpcFrequency,
                Events = result.Events,
                CaptureDurationTicks = result.DurationTicks,
                QueueErrors = result.QueueErrors,
                DamagedReports = result.DamagedReports,
                OverflowCount = result.OverflowCount,
            }), null);
            Say(Loc.T("mouse.unsaved"));
            if (_test != null) Warn(Loc.T("mouse.unsaved"));
            return;
        }

        var view = new TraceView(data);
        WriteSidecar(path, view);
        ShowResult(view, path);
        if (result.AbsoluteReports > 0) Say(Loc.T("mouse.absolute"));
        LoadComparison(view, path);
    }

    /// <summary>How the mouse that was measured is connected, in words.</summary>
    private IReadOnlyList<string>? Way(ListedMouse? mouse)
    {
        if (mouse == null || _usb.Now is not { } now) return null;
        _usb.Follow(mouse.Device.Handle);
        return UsbChain.Route(now.WayTo(mouse));
    }

    private static string? SaveTrace(CaptureResult result, TraceMetadata metadata, out TraceData? data)
    {
        data = null;
        try
        {
            Directory.CreateDirectory(DataDirectory);
            string path = Path.Combine(DataDirectory, $"run-{Stamp}.plab");
            TraceFile.WriteToFile(path, metadata, result.QpcFrequency, result.Events,
                result.DurationTicks, result.QueueErrors, result.DamagedReports, result.OverflowCount);
            data = TraceFile.ReadFromFile(path);
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    private static void WriteSidecar(string tracePath, TraceView view)
    {
        try
        {
            File.WriteAllText(Path.ChangeExtension(tracePath, null) + "_summary.csv", RunReport.BuildSummaryCsv(view.Metrics, view.Score, view.Flags));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sidecar is a convenience; the trace itself is already saved.
        }
    }

    private void CancelRunSilently()
    {
        if (!_running) return;
        StopTimer();
        _session?.CancelRecording();
        _recordingStarted = false;
        CloseRecordingWindow();
        _running = false;
        _activity?.Stop();
        _activity = null;
        EndSession();
        LeaveTest();
    }

    private void ShowCaptureError(Exception ex)
    {
        CancelRunSilently();
        EndSession();
        Warn(Loc.T("mouse.mouseCaptureFailed") + ex.Message);
        LeaveTest();
    }

    private void StopTimer()
    {
        if (_timer == null) return;
        _timer.Stop();
        _timer.Tick -= OnTick;
        _timer = null;
    }

    private void CloseRecordingWindow()
    {
        if (_recordingWindow is not { } window) return;
        _recordingWindow = null;
        window.MarkFinished();
        window.Close();
    }

    // ---- USB activity ----

    private async void OnTimingStart(object sender, RoutedEventArgs e)
    {
        if (IsBusy) return;
        _timing = true;
        PickerPopup.IsOpen = false;
        PickerButton.IsEnabled = TimingStart.IsEnabled = false;
        Listen();
        _timingReport = null;
        _timingPath = null;
        ShowTiming();
        string? failure = null;
        try
        {
            var reply = await ElevatedMeasurement.UsbAsync(_chosen is { } mouse ? UsbTimingProbe.CollectionKey(mouse.Device) : null);
            if (reply is { Success: true, Value: { } report })
            {
                _timingReport = report;
                _timingPath = await SaveTiming(report);
                if (_timingPath == null) failure = Loc.T("mouse.unsaved");
            }
            else failure = InterruptsView.Problem(reply.Code, reply.Error, "timing.failed");
        }
        catch (Exception ex)
        {
            failure = Loc.T("timing.failed") + " " + ex.Message;
            AppLog.Write("USB activity", ex);
        }
        finally
        {
            _timing = false;
            PickerButton.IsEnabled = TimingStart.IsEnabled = true;
            Listen();
        }

        ShowTiming();
        if (failure != null) Say(failure);
    }

    private void OnTimingAll(object sender, RoutedEventArgs e) => TimingChart.SetView(0, 1);

    private static async Task<string?> SaveTiming(UsbTimingReport report)
    {
        try
        {
            Directory.CreateDirectory(DataDirectory);
            string path = Path.Combine(DataDirectory, $"usb-{DateTime.Now:yyyyMMdd-HHmmss-fff}.json");
            await using var output = File.Open(path, FileMode.CreateNew, FileAccess.Write);
            await System.Text.Json.JsonSerializer.SerializeAsync(output, report);
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write("USB activity not saved", ex);
            return null;
        }
    }

    private void ShowTiming()
    {
        TimingChart.Show(_timingReport);
        TimingPrompt.Visibility = _timingReport == null ? Visibility.Visible : Visibility.Collapsed;
        ShowStatus();
    }

    /// <summary>Problems first. A clean recording shows its counts and where it was saved.</summary>
    private string TimingStatus()
    {
        if (_timing) return Loc.T("timing.busy");
        if (_timingReport is not { } r) return Loc.T("system.none");
        var parts = new List<string>();
        if ((r.UcxEnableError | r.UsbPortEnableError | r.Win32kEnableError) != 0)
            parts.Add($"{Loc.T("timing.provider")}: UCX {r.UcxEnableError}, USBPORT {r.UsbPortEnableError}, Win32k {r.Win32kEnableError}");
        else if (r.Incomplete) parts.Add(Loc.T("timing.error"));
        if (r.LateTicks is { } late) parts.Add($"{Loc.T("result.late")} {late.Length.ToString("#,0", Loc.CurrentCulture)}");
        parts.Add($"{Loc.T("irq.lost")} {InterruptText.Lost(r.EventsLost, r.BuffersLost)}");
        parts.Add($"{Loc.T("result.buffered")} {r.Buffered.ToString("#,0", Loc.CurrentCulture)}");
        parts.Add(_timingPath == null ? Loc.T("mouse.liveCaptureNotSaved") : Path.GetFileName(_timingPath));
        return string.Join("     ", parts);
    }

    // ---- Offscreen previews. Loaded never fires there, so no device is listed and no setting is saved. ----

    internal void ShowSetupForPreview(UsbNow usb)
    {
        FillOptions();
        LoadCombo.SelectedIndex = 0;
        _usb.ShowPreview(usb, usb.Mice[0]);
        FillMice();
    }

    internal void ShowTraceForPreview(TraceData data, MatchingRuns? matching, string path)
    {
        ShowResult(new TraceView(data), path);
        Result.ShowRepeats(matching, path);
    }

    internal void ShowButtonsForPreview() => ButtonsPanel.ShowPreviewState();

    internal void ShowTimingForPreview(bool zoom)
    {
        // An 8,000 Hz mouse in microseconds, with short rests of the hand. Three times nothing comes over USB for a while,
        // twice the reports are there and Windows passes them on late.
        (long From, long To)[] usbGaps = [(1_312_500, 1_313_250), (4_620_000, 4_620_875), (8_840_125, 8_840_750)];
        (long From, long To)[] pcGaps = [(2_750_000, 2_750_750), (6_431_250, 6_432_250)];
        static bool In((long From, long To)[] gaps, long t) => gaps.Any(g => t > g.From && t < g.To);
        long[] usb = [.. Enumerable.Range(0, 80000).Where(i => i % 17600 < 16560 && i % 6960 < 6640).Select(i => i * 125L).Where(t => !In(usbGaps, t))];
        long[] Later(int delay) => [.. usb.Where(t => !In(pcGaps, t)).Select(t => t + delay)];
        var reports = Later(60);
        _timingReport = new(1_000_000, 10_000_000, usb, Later(35), reports, usb.Length - reports.Length, 0, 0, 0, false, 0, 0, 0, usb.Length, 0, 1, usb, reports,
            [.. usbGaps.Concat(pcGaps).Select(g => g.To + 60).Order()]);
        _timingPath = Loc.T("timing.preview"); // in place of a file name
        ShowTiming();
        if (zoom) TimingChart.Focus(_timingReport.LateTicks![0]);
    }
}
