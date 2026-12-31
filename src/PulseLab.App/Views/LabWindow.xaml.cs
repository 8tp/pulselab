using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using PulseLab.Core;
using PulseLab.Windows.Capture;

namespace PulseLab.App.Views;

/// <summary>No clickable controls in the test area. Gate at the capture clock, regardless of dispatcher delays.</summary>
public partial class LabWindow : Window
{
    public LabResult? Result { get; private set; }

    public LabWindow(MouseCaptureSession session, int device, LabPlan plan, string prompt)
    {
        InitializeComponent();
        Prompt.Text = prompt;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        long start = 0, end = 0;
        LabRecorder? recorder = null;
        int revision = -1;
        var baseline = session.ReadErrors;
        Loaded += (_, _) =>
        {
            Activate();
            Focus();
            start = Stopwatch.GetTimestamp() + 3 * Stopwatch.Frequency;
            end = start + plan.Seconds * Stopwatch.Frequency;
            recorder = new(device, Stopwatch.Frequency, start, end);
            session.SetLiveSink(recorder.Add);
            timer.Start();
        };
        timer.Tick += (_, _) =>
        {
            long now = Stopwatch.GetTimestamp();
            if (recorder == null) return;
            if (now >= end)
            {
                var errors = session.ReadErrors;
                Result = recorder.Snapshot(end, plan) with
                {
                    QueueErrors = errors.QueueErrors - baseline.QueueErrors,
                    DamagedReports = errors.DamagedReports - baseline.DamagedReports,
                };
                Close();
                return;
            }
            bool ready = now < start;
            double left = ((ready ? start : end) - now) / (double)Stopwatch.Frequency;
            Remaining.Text = ready ? Math.Ceiling(left).ToString("0", Loc.CurrentCulture) : left.ToString("0.0", Loc.CurrentCulture);
            if (!ready && recorder.Revision != revision)
            {
                revision = recorder.Revision;
                Counter.Text = string.Create(Loc.CurrentCulture, $"{recorder.Snapshot(now, plan).Reached:0.###} / {plan.Goal}");
            }
        };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Deactivated += (_, _) => { if (timer.IsEnabled) Close(); };
        Closing += (_, _) => timer.Stop();
        Closed += (_, _) => session.SetLiveSink(null);
    }
}
