using System.Globalization;

namespace PulseLab.Core;

public enum ScoreStatus
{
    Scored,

    /// <summary>Something about the run makes the number unreliable, for example a mouse that hardly moved.</summary>
    Limited,

    /// <summary>Too little was recorded for a score.</summary>
    Insufficient,
}

/// <summary>One line of a score. The first gives points, the others take them away.</summary>
public sealed record ScorePart(string Name, string Shown, double Points);

public sealed record ScoreResult(string Version, ScoreStatus Status, double? Score, IReadOnlyList<ScorePart> Parts, IReadOnlyList<string> Notes)
{
    /// <summary>Always one decimal, so that 9 and 9.0 cannot look like different precision.</summary>
    public string Text(CultureInfo culture) => Score?.ToString("0.0", culture) ?? "—";
}

/// <summary>
/// Every test ends in a score from 0 to 10. Scores are worked out from the saved data each time, so
/// all saved runs share one formula. A changed formula needs a new version. See docs/scoring.md.
/// </summary>
public static class Scoring
{
    public const string TimingVersion = "pulselab-timing-4";
    public const string ButtonsVersion = "pulselab-buttons-1";
    public const string ReactionVersion = "pulselab-reaction-2";

    /// <summary>Reports that are half a period off on average come in pairs instead of evenly.</summary>
    public const double FullTimingError = .5;

    public const double FullReactionMs = 150;
    public const double FalseStartPoints = .5;
    public const int MinimumTrials = 5;

    /// <summary>
    /// Ten points for every expected report, less what late, uneven and queued reports cost. One long
    /// stop can cost all ten: the pointer stands still, however good the rest of the run is.
    /// </summary>
    public static ScoreResult Timing(DeliveryStats m, RunIssue issues = RunIssue.None, double? targetRateHz = null)
    {
        ArgumentNullException.ThrowIfNull(m);
        double period = m.PeriodMs;
        double expectedHz = targetRateHz is > 0 ? targetRateHz.Value : m.PeriodRateHz;

        // A pause of the hand is not the mouse's fault, so it leaves both the count and the time.
        var pauses = m.LateReports.Where(late => late is { Moving: false, Timed: true }).ToArray();
        int counted = m.IntervalCount - pauses.Length;
        double countedMs = m.IntervalsMs.Sum() - pauses.Sum(pause => pause.IntervalMs);
        if (m.IntervalCount < DeliveryAnalysis.MinimumIntervals || period <= 0 || counted <= 0 || countedMs <= 0)
            return None(TimingVersion, $"At least {DeliveryAnalysis.MinimumIntervals} timed intervals are needed.");

        double delivered = Math.Min(1, counted / (countedMs / 1000 * expectedHz));
        int late = m.LateMovingCount;
        // Counted from where a report becomes late, so that one just past the limit costs next to nothing for its length.
        double longest = m.LateReports.Where(l => l.Moving).Select(l => l.IntervalMs).DefaultIfEmpty(0).Max();
        double lateShare = (double)late / m.IntervalCount;

        bool limited = !m.TimingTrusted || (issues & ~RunIssues.Hints) != 0 || m.QueueErrors > 0 || m.DamagedReports > 0;
        return Total(TimingVersion, limited,
        [
            new("Reports delivered", Inv($"{delivered * 100:0.00} %"), delivered * 10),
            new("Late reports", Inv($"{late}"), -4 * Math.Sqrt(Math.Min(1, lateShare / .02))),
            new("Longest late", Inv($"{longest:0.000} ms"), -10 * Math.Min(1, Math.Log10(1 + Math.Max(0, longest - (2 * period))) / 3)),
            new("Timing error", Inv($"{m.TimingError * 100:0.0} %"), -2 * Math.Min(1, m.TimingError / FullTimingError)),
            new("Buffered", Inv($"{m.BufferedShare * 100:0.00} %"), -2 * Math.Min(1, m.BufferedShare / .05)),
        ]);
    }

    /// <summary>Half the points at twice the time, so no session is too slow to show progress.</summary>
    public static ScoreResult Reaction(ReactionSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session.Stats is not { } stats || stats.Count < MinimumTrials)
            return None(ReactionVersion, $"At least {MinimumTrials} trials are needed.");
        return Total(ReactionVersion, false,
        [
            new("Median", Inv($"{stats.Median:0.0} ms"), 10 * Math.Min(1, FullReactionMs / Math.Max(stats.Median, 1))),
            new("False starts", Inv($"{session.FalseStarts}"), -FalseStartPoints * session.FalseStarts),
        ]);
    }

    /// <summary>Points for reaching the goal of a guided test, less one for every fault. Free use has no score.</summary>
    public static ScoreResult? Buttons(LabResult r)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (r.Progress is not double progress) return null;
        if (progress <= 0 || r.Dropped + r.QueueErrors + r.DamagedReports > 0)
            return None(ButtonsVersion, progress <= 0 ? "Nothing was recorded for this test." : "Reports were lost while recording.");

        var goal = new ScorePart("Goal", Inv($"{progress:0.##} / {r.Plan.Goal}"), 10 * Math.Min(1, progress / r.Plan.Goal));
        if (r.Plan.IsWheel)
        {
            var wheel = r.Plan.Axis == WheelAxis.Vertical ? r.Vertical : r.Horizontal;
            double back = wheel.Points.Sum(p => Math.Max(0, -p.Delta * r.Plan.Direction)) / 120.0;
            return Total(ButtonsVersion, false, [goal, new("Steps back", Inv($"{back:0.##}"), -back)]);
        }

        var button = r.Buttons[r.Plan.Button - 1];
        // While holding, a bounce is also an interruption. It counts once.
        return Total(ButtonsVersion, false,
        [
            goal,
            r.Plan.Mode == LabMode.Holds ? new("Interrupted holds", Inv($"{button.PossibleInterruptions}"), -button.PossibleInterruptions)
                : new("Possible bounces", Inv($"{button.Candidates}"), -button.Candidates),
            new("Out of order", Inv($"{button.OrderErrors}"), -button.OrderErrors),
        ]);
    }

    private static ScoreResult None(string version, string note) => new(version, ScoreStatus.Insufficient, null, [], [note]);

    private static ScoreResult Total(string version, bool limited, ScorePart[] parts) => new(version,
        limited ? ScoreStatus.Limited : ScoreStatus.Scored,
        Math.Round(Math.Clamp(parts.Sum(p => p.Points), 0, 10), 1, MidpointRounding.AwayFromZero), parts,
        limited ? ["The run did not pass every check. Read its issues before the score."] : []);

    private static string Inv(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
