using System.Globalization;
using System.Text;

namespace PulseLab.Core;

/// <summary>Text exports of a run: a Markdown report, and the <c>_summary.csv</c> file next to a trace.</summary>
public static class RunReport
{
    public static string BuildMarkdown(TraceData data, DeliveryStats m, ScoreResult score, RunIssue issues, string? appVersion = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(m);
        ArgumentNullException.ThrowIfNull(score);

        appVersion ??= typeof(RunReport).Assembly.GetName().Version!.ToString(3);
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine("# PulseLab report — Mouse delivery");
        sb.AppendLine();
        sb.AppendLine(string.Create(inv, $"- **Recorded:** {data.Metadata.CreatedUtc:yyyy-MM-dd HH:mm:ss} UTC"));
        sb.AppendLine($"- **Device:** {data.Metadata.DeviceName ?? "(unknown)"} (id {m.PrimaryDeviceId})");
        if (data.Metadata.UsbRevision != null) sb.AppendLine($"- **USB revision:** {data.Metadata.UsbRevision}");
        if (data.Metadata.UsbBcdDevice != null || data.Metadata.HidVersion != null)
            sb.AppendLine($"- **Descriptor revisions:** {RunStore.Revisions(data.Metadata)} (may identify the receiver)");
        if (data.Metadata.HidProduct is string name)
            sb.AppendLine($"- **HID product:** {System.Net.WebUtility.HtmlEncode(name.ReplaceLineEndings(" "))}");
        if (data.Metadata.UsbRoute is { Count: > 0 } way)
            sb.AppendLine($"- **Connected through:** {System.Net.WebUtility.HtmlEncode(string.Join(" › ", way).ReplaceLineEndings(" "))}");
        sb.AppendLine($"- **PC load:** {RunStore.LoadOf(data.Metadata)}");
        sb.AppendLine(string.Create(inv, $"- **Mouse set to:** {(data.Metadata.TargetRateHz is double t ? $"{t:0} Hz" : "not given")}"));
        sb.AppendLine(string.Create(inv, $"- **Recording:** {m.CaptureDurationMs / 1000.0:0.000} s, {m.ReportCount:N0} reports"));
        sb.AppendLine($"- **Score:** {FormatScore(score)}  ({score.Version})");
        sb.AppendLine($"- **Issues:** {(issues == RunIssue.None ? "none" : issues.ToString())}");
        sb.AppendLine("- **What this is:** the time between reports as Windows delivers them. It says nothing about the time inside the mouse, on the cable, or from a click to the screen.");
        sb.AppendLine();

        sb.AppendLine("## Numbers");
        sb.AppendLine();
        sb.AppendLine("| What | Value |");
        sb.AppendLine("|---|---|");
        if (m.IntervalCount > 0)
        {
            sb.AppendLine(string.Create(inv, $"| Rate | {m.PeriodRateHz:0.0} Hz{(m.KnownRate ? "" : ", measured")} |"));
            sb.AppendLine(string.Create(inv, $"| Time between reports at this rate | {m.PeriodMs:0.000} ms |"));
            sb.AppendLine(string.Create(inv, $"| Median interval | {m.MedianMs:0.000} ms |"));
            sb.AppendLine(string.Create(inv, $"| Timing error | {m.TimingError * 100.0:0.0}% |"));
            sb.AppendLine(string.Create(inv, $"| Middle 50 % | {m.IqrMs:0.000} ms |"));
            sb.AppendLine(string.Create(inv, $"| p01 / p95 / p99 / p99.9 | {m.P01Ms:0.000} / {m.P95Ms:0.000} / {m.P99Ms:0.000} / {m.P999Ms:0.000} ms |"));
            sb.AppendLine(string.Create(inv, $"| Longest interval | {m.LongestMs:0.000} ms |"));
            sb.AppendLine(string.Create(inv, $"| Late, over 2 intervals | {m.LateCount} |"));
            sb.AppendLine(string.Create(inv, $"| Late while moving | {m.LateMovingCount} |"));
            sb.AppendLine(string.Create(inv, $"| Late around a pause | {m.LatePausedCount} |"));
        }

        sb.AppendLine(string.Create(inv, $"| Early, under half an interval | {m.EarlyShare * 100.0:0.00}% |"));
        sb.AppendLine(string.Create(inv, $"| Late, over 3 intervals | {m.FarLateShare * 100.0:0.00}% |"));
        sb.AppendLine(string.Create(inv, $"| Timed intervals | {m.IntervalCount:N0} of {Math.Max(m.ReportCount - 1, 0):N0} |"));
        sb.AppendLine(string.Create(inv, $"| Buffered | {m.BufferedShare * 100.0:0.00}% ({m.BufferedReportCount} reports, largest batch {m.LargestBatch}) |"));
        sb.AppendLine(string.Create(inv, $"| Left out: buffered / clock | {m.SkippedQueuedCount} / {m.SkippedClockCount} |"));
        sb.AppendLine(string.Create(inv, $"| Reports per second | {m.ReportRateHz:0.0} |"));
        sb.AppendLine(string.Create(inv, $"| Counts per second | {m.CountsPerSecond:0} |"));
        sb.AppendLine(string.Create(inv, $"| Timed one by one | {(m.TimingTrusted ? "enough" : "too few")} |"));
        sb.AppendLine();

        if (score.Parts.Count > 0)
        {
            sb.AppendLine("## Score");
            sb.AppendLine();
            sb.AppendLine("Late reports and missing time do not count while the mouse was at rest.");
            sb.AppendLine();
            sb.AppendLine("| Part | Measured | Points |");
            sb.AppendLine("|---|---|---|");
            foreach (ScorePart part in score.Parts)
            {
                sb.AppendLine(string.Create(inv, $"| {part.Name} | {part.Shown} | {part.Points:0.00} |"));
            }

            sb.AppendLine();
        }

        if (score.Notes.Count > 0)
        {
            sb.AppendLine("## Score notes");
            sb.AppendLine();
            foreach (string note in score.Notes)
            {
                sb.AppendLine("- " + note);
            }

            sb.AppendLine();
        }

        sb.AppendLine("## Issues");
        sb.AppendLine();
        IReadOnlyList<string> notes = RunIssues.Describe(issues);
        if (notes.Count == 0)
        {
            sb.AppendLine("- None.");
        }
        else
        {
            foreach (string note in notes)
            {
                sb.AppendLine("- " + note);
            }
        }

        if (m.QueueErrors > 0 || m.DamagedReports > 0)
        {
            sb.AppendLine(string.Create(inv, $"- Read errors: {m.QueueErrors} in the queue, {m.DamagedReports} damaged reports."));
        }

        sb.AppendLine();
        sb.AppendLine($"Generated by PulseLab {appVersion}. This report names neither you nor your PC.");
        return sb.ToString();
    }

    public static string BuildSummaryCsv(DeliveryStats m, ScoreResult score, RunIssue issues)
    {
        ArgumentNullException.ThrowIfNull(m);
        ArgumentNullException.ThrowIfNull(score);

        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine("section,key,value");
        void Row(string section, string key, string value) => sb.AppendLine($"{section},{key},{Csv(value)}");

        Row("recording", "reports", m.ReportCount.ToString(inv));
        Row("recording", "timed_intervals", m.IntervalCount.ToString(inv));
        Row("recording", "duration_s", (m.CaptureDurationMs / 1000.0).ToString("0.000", inv));
        Row("recording", "span_s", (m.SpanMs / 1000.0).ToString("0.000", inv));
        Row("delivery", "period_ms", m.PeriodMs.ToString("0.0000", inv));
        Row("delivery", "period_rate_hz", m.PeriodRateHz.ToString("0.00", inv));
        Row("delivery", "known_rate", m.KnownRate ? "true" : "false");
        Row("delivery", "timing_error", m.TimingError.ToString("0.00000", inv));
        Row("delivery", "median_ms", m.MedianMs.ToString("0.0000", inv));
        Row("delivery", "iqr_ms", m.IqrMs.ToString("0.0000", inv));
        Row("delivery", "p01_ms", m.P01Ms.ToString("0.0000", inv));
        Row("delivery", "p95_ms", m.P95Ms.ToString("0.0000", inv));
        Row("delivery", "p99_ms", m.P99Ms.ToString("0.0000", inv));
        Row("delivery", "p99_9_ms", m.P999Ms.ToString("0.0000", inv));
        Row("delivery", "longest_ms", m.LongestMs.ToString("0.0000", inv));
        Row("delivery", "early_share", m.EarlyShare.ToString("0.00000", inv));
        Row("delivery", "far_late_share", m.FarLateShare.ToString("0.00000", inv));
        Row("delivery", "late", m.LateCount.ToString(inv));
        Row("delivery", "late_moving", m.LateMovingCount.ToString(inv));
        Row("delivery", "late_paused", m.LatePausedCount.ToString(inv));
        Row("delivery", "early", m.EarlyCount.ToString(inv));
        Row("delivery", "buffered_share", m.BufferedShare.ToString("0.00000", inv));
        Row("delivery", "largest_batch", m.LargestBatch.ToString(inv));
        Row("delivery", "window_rate_hz", m.WindowRateHz.ToString("0.00", inv));
        Row("delivery", "report_rate_hz", m.ReportRateHz.ToString("0.00", inv));
        Row("delivery", "timing_trusted", m.TimingTrusted ? "true" : "false");
        Row("movement", "counts", m.PointerCounts.ToString(inv));
        Row("movement", "moving_reports", m.MovingReportCount.ToString(inv));
        Row("movement", "moving_s", (m.MovingMs / 1000.0).ToString("0.000", inv));
        Row("movement", "counts_per_second", m.CountsPerSecond.ToString("0.0", inv));
        Row("movement", "counts_per_moving_report", m.CountsPerMovingReport.ToString("0.000", inv));
        Row("score", "version", score.Version);
        Row("score", "status", score.Status.ToString());
        Row("score", "score", score.Score?.ToString("0.0", inv) ?? "");
        Row("issues", "found", issues.ToString());
        foreach (ScorePart part in score.Parts)
        {
            Row("score_part", part.Name, part.Points.ToString("0.000", inv));
        }

        return sb.ToString();
    }

    private static string FormatScore(ScoreResult score) => score.Status switch
    {
        ScoreStatus.Scored when score.Score is double s => string.Create(CultureInfo.InvariantCulture, $"{s:0.0} / 10"),
        ScoreStatus.Limited when score.Score is double s => string.Create(CultureInfo.InvariantCulture, $"{s:0.0} / 10 (limited run)"),
        _ => "not scored (insufficient data)",
    };

    private static string Csv(string value) =>
        value.Contains(',', StringComparison.Ordinal) || value.Contains('"', StringComparison.Ordinal)
            ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : value;
}
