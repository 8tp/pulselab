using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using PulseLab.Core;
using PulseLab.Windows.Capture;

namespace PulseLab.App.Views;

/// <summary>On the left the buttons as they are pressed, on the right the tests with a goal.</summary>
public partial class ButtonsView : UserControl
{
    private sealed record EventRow(string Number, string Button, string Edge, string Interval, string Note, double Opacity = 1);

    private static readonly double[] LiveWidths = [0, 62, 86, 86];
    private static readonly LabMode[] Modes = [LabMode.Slow, LabMode.Fast, LabMode.Clicks, LabMode.Holds, LabMode.Doubles];
    private static readonly string[] Directions = ["↑", "↓", "→", "←"];
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly List<LabResult> _attempts = [];
    private MouseCaptureSession? _session;
    private string? _mouse;
    private int _device = -1, _revision = -1;
    private LabRecorder? _live;
    private LabResult? _latest;
    private long _start, _flash;
    private readonly long[] _pressedUntil = new long[5];
    private (int QueueErrors, int DamagedReports) _baseline;
    private bool _updating;

    public ButtonsView()
    {
        InitializeComponent();
        _timer.Tick += Tick;
        RefreshLanguage();
    }

    /// <summary>A button or the wheel of this mouse was used. The number is its place in the session's list.</summary>
    public event Action<int>? MouseUsed;

    /// <summary>A guided test is open and has the session to itself.</summary>
    public bool Testing { get; private set; }

    /// <param name="device">Its place in the session's list, or -1 to take the first one that is used.</param>
    /// <param name="mouse">Tells mice apart. Earlier tests stay as long as this is the same.</param>
    public void Attach(MouseCaptureSession session, int device, string? mouse)
    {
        if (_mouse != mouse)
        {
            _attempts.Clear();
            _mouse = mouse;
            RefreshAttempts(0);
        }
        _device = device;
        _session = session;
        ResetLive();
        UpdatePlan();
    }

    public void Detach()
    {
        _timer.Stop();
        _session?.SetLiveSink(null);
        _session = null;
        _live = null;
        _latest = null;
        StartTest.IsEnabled = false;
    }

    private void ResetLive()
    {
        _revision = -1;
        _start = Stopwatch.GetTimestamp();
        _baseline = _session?.ReadErrors ?? default;
        _latest = null;
        _flash = 0;
        Array.Clear(_pressedUntil);
        _live = new(_device, Stopwatch.Frequency, _start);
        _session?.SetLiveSink(_live.Add);
        _timer.Start();
        Tick(null, EventArgs.Empty);
    }

    private void OnResetClick(object sender, RoutedEventArgs e)
    {
        AttemptBox.SelectedIndex = 0;
        ResetLive();
    }

    private void Tick(object? sender, EventArgs e)
    {
        if (_live == null) return;
        long now = Stopwatch.GetTimestamp();
        if (_revision != _live.Revision)
        {
            _revision = _live.Revision;
            var errors = _session?.ReadErrors ?? default;
            var result = _live.Snapshot(now, new()) with
            {
                QueueErrors = errors.QueueErrors - _baseline.QueueErrors,
                DamagedReports = errors.DamagedReports - _baseline.DamagedReports,
            };
            if (result.Vertical.Points.Count + result.Horizontal.Points.Count >
                (_latest?.Vertical.Points.Count ?? 0) + (_latest?.Horizontal.Points.Count ?? 0))
                _flash = now + Stopwatch.Frequency / 4;
            foreach (var t in result.Transitions.Skip(_latest?.Transitions.Count ?? 0))
                if (t.Edge == ButtonEdge.Down) _pressedUntil[t.Button - 1] = now + Stopwatch.Frequency / 8;
            _latest = result;
            if (result.DeviceId >= 0 && result.Reports.Count > 0) MouseUsed?.Invoke(result.DeviceId);
            ShowLive(result);
            if (AttemptBox.SelectedIndex == 0) ShowResults(result);
        }
        else if (_latest is { Reports.Count: > 0 } last && now - _start >= (last.Seconds + 1) * Stopwatch.Frequency)
        {
            // Include idle time in whole-window rates without replaying every event on each timer tick.
            double seconds = (now - _start) / (double)Stopwatch.Frequency;
            WheelResult Update(WheelResult w) => w with { ReportsPerSecond = w.Points.Count / seconds };
            _latest = last with { Seconds = seconds, Vertical = Update(last.Vertical), Horizontal = Update(last.Horizontal) };
            if (AttemptBox.SelectedIndex == 0) ShowNumbers(_latest);
        }
        if (_latest == null) return;
        PaintMouse(_latest, now);
    }

    private static string Number(double? n) => n?.ToString("#,0.###", Loc.CurrentCulture) ?? "—";
    private static string Ms(double? n) => n is double ms ? ms.ToString(ms < 100 ? "0.0" : "#,0", Loc.CurrentCulture) + " ms" : "—";
    private static string Mode(LabMode mode) => Loc.T("lab." + mode);

    private void ShowLive(LabResult r)
    {
        LiveRows.Children.Clear();
        foreach (var button in r.Buttons)
        {
            // The shortest re-press is the one that would show a worn switch.
            var presses = r.Transitions.Where(t => t.Button == button.Button && t.Edge == ButtonEdge.Down);
            double? shortest = presses.Min(t => t.ReleaseToPressMs);
            double? hold = r.Transitions.LastOrDefault(t => t.Button == button.Button && t.Edge == ButtonEdge.Up)?.HoldMs;
            LiveRows.Children.Add(Ui.Line());
            LiveRows.Children.Add(Ui.Cells(LiveWidths, Ui.Text("M" + button.Button), Ui.Right(Number(button.Presses)),
                Ui.Right(Ms(hold)), Ui.Right(Ms(shortest), button.Candidates > 0 ? "Bad" : "Text")));
        }

        LiveRows.Children.Add(Ui.Line());
        LiveRows.Children.Add(Ui.Cells(LiveWidths, Ui.Text(Loc.T("lab.wheelTitle")), Ui.Right(Number(r.Vertical.TravelSteps + r.Horizontal.TravelSteps)), null, null));
        PaintMouse(r, Stopwatch.GetTimestamp());
    }

    private void PaintMouse(LabResult r, long now)
    {
        bool Active(int i) => r.Buttons[i].Incomplete || _pressedUntil[i] > now || (i == 2 && now < _flash);
        Path[] regions = [BtnLeft, BtnRight, BtnWheel, BtnSide1, BtnSide2];
        for (int i = 0; i < 5; i++) SetPressed(regions[i], Active(i));
        LeftLabel.SetResourceReference(TextBlock.ForegroundProperty, Active(0) ? "WindowBrush" : "DimBrush");
        RightLabel.SetResourceReference(TextBlock.ForegroundProperty, Active(1) ? "WindowBrush" : "DimBrush");
    }

    private static void SetPressed(Path region, bool pressed)
    {
        region.SetResourceReference(Shape.FillProperty, pressed ? "TextBrush" : "PaneBrush");
    }

    internal void RefreshLanguage()
    {
        _updating = true;
        int index = Math.Max(0, ModeBox.SelectedIndex);
        ModeBox.ItemsSource = Modes.Select(Mode).ToArray();
        ModeBox.SelectedIndex = index;
        _updating = false;
        LiveHead.Children.Clear();
        LiveHead.Children.Add(Ui.Cells(LiveWidths, null, Ui.Right(Loc.T("lab.presses"), "Dim"), Ui.Right(Loc.T("lab.hold"), "Dim"), Ui.Right(Loc.T("lab.repress"), "Dim")));
        UpdatePlan();
        RefreshAttempts(Math.Max(0, AttemptBox.SelectedIndex));
        ShowLive(_latest ?? Blank);
        ShowResults(Selected ?? Blank);
    }

    private static LabResult Blank => new LabRecorder(0, 1000, 0).Snapshot(0, new());

    private void RefreshAttempts(int index)
    {
        AttemptBox.ItemsSource = new[] { Mode(LabMode.Free) }.Concat(_attempts.Select((a, i) =>
            $"#{i + 1}   {a.Score?.Text(Loc.CurrentCulture)}   {Mode(a.Plan.Mode)} {Target(a.Plan)}")).ToArray();
        AttemptBox.SelectedIndex = index;
    }

    private static string Target(LabPlan p) => !p.IsWheel ? $"M{p.Button}" :
        Directions[(p.Axis == WheelAxis.Horizontal ? 2 : 0) + (p.Direction == 1 ? 0 : 1)];

    private LabPlan Plan => new(Modes[ModeBox.SelectedIndex], TargetBox.SelectedIndex + 1,
        TargetBox.SelectedIndex >= 2 ? WheelAxis.Horizontal : WheelAxis.Vertical,
        TargetBox.SelectedIndex % 2 == 0 ? 1 : -1);

    private static string Prompt(LabPlan plan) => Loc.T("lab.prompt" + (plan.IsWheel ? "Wheel" : plan.Mode.ToString()),
        Target(plan), plan.Goal, plan.Seconds, Mode(plan.Mode));

    private void PlanChanged(object sender, SelectionChangedEventArgs e) => UpdatePlan();

    private void UpdatePlan()
    {
        if (_updating || ModeBox.SelectedIndex < 0) return;
        bool wheel = Modes[ModeBox.SelectedIndex] is LabMode.Slow or LabMode.Fast;
        if (TargetBox.Items.Count != (wheel ? 4 : 5))
        {
            _updating = true;
            TargetBox.ItemsSource = wheel ? Directions : ["M1", "M2", "M3", "M4", "M5"];
            TargetBox.SelectedIndex = 0;
            _updating = false;
        }
        StartTest.Content = Loc.T("reaction.start");
        StartTest.IsEnabled = _session != null;
        PlanInfo.ToolTip = Prompt(Plan) + "\n\n" + Loc.T("lab.keep");
    }

    private void OnStart(object sender, RoutedEventArgs e)
    {
        if (_session == null) return;
        _timer.Stop();
        // The mouse that the live view follows is also the one to test.
        int device = _device >= 0 ? _device : _latest?.DeviceId ?? -1;
        var window = new LabWindow(_session, device, Plan, Prompt(Plan)) { Owner = Window.GetWindow(this) };
        Testing = true;
        try
        {
            window.ShowDialog();
        }
        finally
        {
            Testing = false;
            if (_session != null) ResetLive();
        }

        if (window.Result is not { } result) return;
        if (_attempts.Count == 32) _attempts.RemoveAt(0);
        _attempts.Add(result);
        RefreshAttempts(_attempts.Count);
        if (result.Plan.IsWheel)
        {
            // Offer the next direction, then the faster pass on the same axis.
            TargetBox.SelectedIndex ^= 1;
            if (result.Plan.Direction < 0) ModeBox.SelectedIndex = 1;
        }
    }

    private LabResult? Selected => AttemptBox.SelectedIndex > 0 ? _attempts[AttemptBox.SelectedIndex - 1] : _latest;

    private void AttemptChanged(object sender, SelectionChangedEventArgs? e)
    {
        if (Selected is { } r) ShowResults(r);
    }

    private void ShowResults(LabResult r)
    {
        ExportButton.IsEnabled = r.Reports.Count > 0;
        Outcome.Text = r.NoTravel == true ? Loc.T("lab.silent")
            : r.Reached is double reached ? $"{Mode(r.Plan.Mode)} {Target(r.Plan)}   {Number(reached)} / {r.Plan.Goal}" : "";
        Outcome.SetResourceReference(TextBlock.ForegroundProperty, r.NoTravel == true || r.BelowGoal == true ? "BadBrush" : "TextBrush");
        Outcome.ToolTip = r.BelowGoal == true ? Loc.T("lab.short") : null;

        ScorePane.Visibility = r.Score == null ? Visibility.Collapsed : Visibility.Visible;
        if (r.Score is { } score) Ui.ShowScore(Score, ScoreInfo, score);

        bool horizontal = r.Horizontal.Points.Count > 0, vertical = r.Vertical.Points.Count > 0 || !horizontal;
        HorizontalRow.Height = horizontal ? new(1, GridUnitType.Star) : new(0);
        ((Grid)VerticalPlot.Parent).RowDefinitions[1].Height = vertical ? new(1, GridUnitType.Star) : new(0);
        VerticalPlot.Show(r.Vertical);
        HorizontalPlot.Show(r.Horizontal);
        ShowNumbers(r);

        Events.ItemsSource = r.Transitions.TakeLast(200).Reverse().Select(t =>
        {
            var report = r.Reports[t.Report - 1];
            string note = t.Candidate ? Loc.T("lab.bounce") : t.PossibleInterruption ? Loc.T("lab.break") : report.Simultaneous ? Loc.T("lab.shared") : "";
            string edge = Loc.T(t.Edge switch
            {
                ButtonEdge.Down => "lab.down", ButtonEdge.Up => "lab.up", _ => "lab.order",
            });
            return new EventRow(Number(t.Report), "M" + t.Button, edge, Ms(t.Edge == ButtonEdge.Up ? t.HoldMs : t.ReleaseToPressMs), note);
        }).ToArray();
    }

    /// <summary>Wheel numbers always, then only the problems that happened.</summary>
    private void ShowNumbers(LabResult r)
    {
        Numbers.Children.Clear();
        void Add(string key, string value, bool bad = false, string? tip = null) => Numbers.Children.Add(Ui.Row(Loc.T(key), value, tip: tip, color: bad ? "Bad" : "Text"));
        void Problem(string key, int count, string? tip = null)
        {
            if (count > 0) Add(key, Number(count), true, tip);
        }

        foreach (var wheel in new[] { r.Vertical, r.Horizontal })
        {
            if (wheel.Axis == WheelAxis.Horizontal && wheel.Points.Count == 0) continue;
            if (wheel.Axis == WheelAxis.Horizontal) Numbers.Children.Add(Ui.Text("↔", "Dim"));
            Add("lab.travel", Number(wheel.TravelSteps));
            Add("lab.net", Number(wheel.NetSteps));
            Add("lab.perSecond", Number(wheel.ReportsPerSecond is double rate ? Math.Round(rate, 1) : null));
            Add("lab.longest", Ms(wheel.LongestGapMs));
            Add("lab.reversals", Number(wheel.Reversals), wheel.Opposite > 0, Loc.T("lab.reversalsTip"));
        }

        Problem("lab.extra", r.Extra, Loc.T("lab.extraTip"));
        Problem("lab.candidates", r.Buttons.Sum(b => b.Candidates), Loc.T("lab.bounceTip"));
        Problem("lab.breaks", r.Buttons.Sum(b => b.PossibleInterruptions));
        Problem("lab.orderErrors", r.Buttons.Sum(b => b.OrderErrors));
        Problem("lab.untimed", r.UnknownTiming, Loc.T("lab.untimedTip"));
        Problem("lab.ambiguous", r.AmbiguousWheelReports);
        Problem("irq.lost", r.Dropped + (int)(r.QueueErrors + r.DamagedReports));
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } result) return;
        var dialog = new SaveFileDialog { FileName = "PulseLab-buttons.json", Filter = "JSON|*.json" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            using var output = System.IO.File.Create(dialog.FileName);
            JsonSerializer.Serialize(output, new { Schema = 1, ButtonLab.CandidateMs, ButtonLab.InterruptionMs,
                ButtonLab.DoubleMs, ButtonLab.HoldMs, Result = result },
                new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } });
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(Window.GetWindow(this), ex.Message, "PulseLab", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    public void ShowPreviewState()
    {
        _device = 0;
        ModeBox.SelectedIndex = 1;
        UpdatePlan();
        StartTest.IsEnabled = true;
        var rec = new LabRecorder(0, 1000, 0);
        var events = Enumerable.Range(0, 40).Select(i => new InputEvent(103 + 156 * i, 0, 0, 0, InputEvent.Wheel, i == 6 ? StampKind.Shared : StampKind.Own,
            InputSource.Mouse, i, 0, 1, (short)(i is 12 or 29 ? -60 : i % 3 == 0 ? 120 : 60))).ToList();
        // Six clicks, a double-click and one bounce, with the right button still held.
        (long Down, int Hold)[] clicks = [(4000, 82), (4420, 74), (4555, 79), (5030, 88), (5126, 41), (5600, 77)];
        int next = 40;
        foreach (var (down, hold) in clicks)
        {
            events.Add(new(down, 0, 0, 0, InputEvent.LeftDown, 0, 0, next++, 0, 1));
            events.Add(new(down + hold, 0, 0, 0, InputEvent.LeftUp, 0, 0, next++, 0, 1));
        }

        events.Add(new(6100, 0, 0, 0, InputEvent.RightDown, 0, 0, next, 0, 1));
        foreach (var e in events.OrderBy(e => e.Ticks)) rec.Add(e);
        _latest = rec.Snapshot(6400, new());
        ShowLive(_latest);
        _attempts.Add(rec.Snapshot(6400, new(LabMode.Fast)));
        RefreshAttempts(1);
        PaintMouse(_latest, Stopwatch.GetTimestamp());
    }
}
