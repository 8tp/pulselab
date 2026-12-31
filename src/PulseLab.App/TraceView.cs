using PulseLab.Core;

namespace PulseLab.App;

/// <summary>Everything the result screen and the saved image draw, worked out once per trace.</summary>
public sealed class TraceView
{
    public TraceData Data { get; }
    public DeliveryStats Metrics { get; }
    public RunIssue Flags { get; }
    public RunFinding Finding { get; }
    public ScoreResult Score { get; }
    public IntervalSeries Series { get; }

    /// <summary>X counts carried by each report after the first, on the same time base as <see cref="Series"/>.</summary>
    public int[] Counts { get; }

    /// <summary>Microseconds suit a mouse. Milliseconds suit a slow device or a run with a long stop.</summary>
    public bool Micro { get; }

    public string Unit => Micro ? "µs" : "ms";
    public double PerMs => Micro ? 1000 : 1;
    public double Seconds => Metrics.SpanMs / 1000;

    public TraceView(TraceData data)
    {
        Data = data;
        Metrics = data.Analyze();
        Flags = RunIssues.Find(data, Metrics);
        Finding = RunFinding.For(Metrics, Flags, data.Metadata.TargetRateHz);
        Score = Scoring.Timing(Metrics, Flags, data.Metadata.TargetRateHz);
        Series = IntervalSeries.Build(data, Metrics);
        Micro = Metrics.PeriodMs <= 2.5 && Metrics.LongestMs < 100;
        Counts = new int[Series.Values.Length];
        int i = -1;
        foreach (InputEvent e in data.Events)
        {
            if (e.DeviceId != Metrics.PrimaryDeviceId || e.Source != Metrics.PrimarySource) continue;
            if (i >= 0 && i < Counts.Length) Counts[i] = e.Dx;
            i++;
        }
    }

    /// <summary>An interval in the unit of this run, with one decimal in microseconds and three in milliseconds.</summary>
    public string Number(double ms) => (ms * PerMs).ToString(Micro ? "#,0.0" : "#,0.000", Loc.CurrentCulture);

    /// <summary>A round interval such as the late limit: "250 µs", "2 ms".</summary>
    public string Short(double ms) => (ms * PerMs).ToString(Micro ? "#,0" : "#,0.###", Loc.CurrentCulture) + " " + Unit;

    /// <summary>A stop, in whichever of ms or s reads best.</summary>
    public static string Duration(double ms) => ms < 1000
        ? ms.ToString("0", Loc.CurrentCulture) + " ms" : (ms / 1000).ToString("0.0", Loc.CurrentCulture) + " s";

    public static string Title(RunFinding finding, double? target) => finding.Kind switch
    {
        FindingKind.Stopped => Loc.T("finding.stopped", Duration(finding.Value)),
        FindingKind.Brief => Loc.T("finding.brief", Duration(finding.Value)),
        FindingKind.WrongRate => Loc.T("finding.rate", finding.Value, target ?? 0),
        FindingKind.LowRate => Loc.T("finding.low", finding.Value),
        FindingKind.Late => Loc.T("finding.late", finding.Value),
        FindingKind.Clean => Loc.T("finding.clean"),
        FindingKind.Overflow => Loc.T("verdict.overflow"),
        FindingKind.ReadErrors => Loc.T("verdict.errors"),
        FindingKind.TooShort => Loc.T("verdict.short"),
        FindingKind.Still => Loc.T("verdict.still"),
        FindingKind.TooSlow => Loc.T("verdict.slow"),
        FindingKind.Queued => Loc.T("verdict.queue"),
        FindingKind.MultipleMice => Loc.T("verdict.multiple"),
        _ => Loc.T("verdict.empty"),
    };

    /// <summary>What the finding means and what to do about it. Shown on hover.</summary>
    public string Detail() => Finding.Kind switch
    {
        FindingKind.Stopped => Loc.T("finding.stopped.tip"),
        FindingKind.Brief => Loc.T("finding.brief.tip"),
        FindingKind.WrongRate => Loc.T("note.rate"),
        FindingKind.LowRate => Loc.T("finding.low.tip"),
        FindingKind.Late => Loc.T("finding.late.tip"),
        FindingKind.Clean => Loc.T("finding.clean.tip"),
        FindingKind.Overflow => Loc.T("note.overflow"),
        FindingKind.ReadErrors => Loc.T("note.errors", Metrics.QueueErrors, Metrics.DamagedReports),
        FindingKind.TooSlow => Loc.T("note.slow"),
        FindingKind.Queued => Loc.T("note.queue"),
        FindingKind.MultipleMice => Loc.T("note.multiple"),
        _ => Loc.T("note.repeat"),
    };
}
