namespace PulseLab.Core;

/// <summary>Localize presentation without changing stable CLI fields, saved traces, or scoring arithmetic.</summary>
public static class ResultText
{
    public static List<string> Issues(RunIssue issues)
    {
        var notes = new List<string>();
        void Add(RunIssue issue, string key)
        {
            if (issues.HasFlag(issue)) notes.Add(Loc.T("note." + key, DeliveryAnalysis.MinimumIntervals));
        }
        Add(RunIssue.ReportsLost, "overflow");
        Add(RunIssue.SecondMouse, "multiple");
        Add(RunIssue.TooFewReports, "short");
        Add(RunIssue.ManyQueued, "queue");
        Add(RunIssue.NoPeriod, "unknown");
        Add(RunIssue.OtherRate, "rate");
        Add(RunIssue.LittleMovement, "brief");
        Add(RunIssue.SlowHand, "slow");
        Add(RunIssue.BelowPortRate, "port");
        Add(RunIssue.UnusualRate, "unusual");
        return notes;
    }

    /// <summary>How a score came about: the rule, a caveat if there is one, then every part that changed the number.</summary>
    public static string ScoreTip(ScoreResult score)
    {
        string rule = Loc.T(score.Version switch
        {
            Scoring.ReactionVersion => "score.reactionTip",
            Scoring.ButtonsVersion => "score.buttonsTip",
            _ => "score.timingTip",
        });
        string? caveat = score.Status switch
        {
            ScoreStatus.Limited => Loc.T("note.limited"),
            ScoreStatus.Insufficient when score.Version == Scoring.TimingVersion => Loc.T("note.short", DeliveryAnalysis.MinimumIntervals),
            ScoreStatus.Insufficient when score.Version == Scoring.ReactionVersion => Loc.T("score.trials", Scoring.MinimumTrials),
            _ => null,
        };
        var parts = score.Parts.Where(part => Math.Abs(part.Points) >= .005).Select(part =>
            $"{Part(part.Name)} {Value(part.Shown)}:  {part.Points.ToString("0.00;−0.00", Loc.CurrentCulture)}");
        return string.Join("\n\n", new[] { rule, caveat, string.Join("\n", parts) }.Where(text => !string.IsNullOrEmpty(text)));
    }

    /// <summary>One stop in <see cref="TraceMetadata.UsbRoute"/>. The others are names or need no translation.</summary>
    public const string Chipset = "Chipset";

    /// <summary>"CPU › Chipset › USB 3.20 › Monitor hub", or null for a run without it.</summary>
    public static string? Route(TraceMetadata data) => data.UsbRoute is not { Count: > 0 } way ? null
        : string.Join(" › ", way.Select(stop => stop == Chipset ? Loc.T("usb.chipset") : stop));

    public static string Load(string load) => load switch
    {
        RunStore.DefaultLoad => Loc.T("load.idle"),
        "Desktop" => Loc.T("load.desktop"),
        "Gaming" => Loc.T("load.gaming"),
        _ => load,
    };

    private static string Part(string name) => Loc.T(name switch
    {
        "Reports delivered" => "score.delivered",
        "Late reports" => "result.late",
        "Longest late" => "metric.max",
        "Timing error" => "metric.error",
        "Buffered" => "result.buffered",
        "Median" => "metric.median",
        "False starts" => "reaction.false",
        "Goal" => "score.goal",
        "Steps back" => "score.back",
        "Interrupted holds" => "lab.breaks",
        "Possible bounces" => "lab.candidates",
        "Out of order" => "lab.orderErrors",
        _ => throw new ArgumentException(name),
    });

    private static string Value(string invariant) => invariant
        .Replace(".", Loc.CurrentCulture.NumberFormat.NumberDecimalSeparator, StringComparison.Ordinal);

    public static string Reason(string reason) => reason switch
    {
        "synthetic trace" => Loc.T("compare.synthetic"),
        "anonymous trace" => Loc.T("compare.anonymous"),
        "invalid or limited run" or "current run ineligible" => Loc.T("compare.invalid"),
        "ambiguous device or revision" => Loc.T("compare.ambiguous"),
        "different device" => Loc.T("compare.otherDevice"),
        "different target rate" or "different measured rate" => Loc.T("compare.otherRate"),
        "different PC load" => Loc.T("compare.otherLoad"),
        "unknown device" => Loc.T("compare.unknown"),
        _ => reason.Replace("different USB revision", "USB REV", StringComparison.Ordinal),
    };
}
