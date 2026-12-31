using System.Text.RegularExpressions;

namespace PulseLab.Core;

public sealed record RunSummary
{
    public required string Path { get; init; }
    public required TraceMetadata Metadata { get; init; }
    public required DeliveryStats Metrics { get; init; }
    public required ScoreResult Score { get; init; }
    public required RunIssue Flags { get; init; }
    public required bool Synthetic { get; init; }

    /// <summary>The longest wait for a report while the mouse was moving, or null without a late one.</summary>
    public double? LongestLateMs { get; init; }

    public DateTimeOffset RecordedUtc => Metadata.CreatedUtc;
    public string DeviceName => RunStore.DeviceKey(Metadata.DeviceName);
    public string DeviceKey => Metadata.DeviceIdentity ?? DeviceName;
    public string Load => RunStore.LoadOf(Metadata);
}

/// <summary>Runs of one mouse while the PC did one kind of work. Late is the middle one of its runs, for ten seconds of recording.</summary>
public sealed record LoadLate(string Load, int Runs, double Late);

public sealed record LeftOutRun(string Path, string Reason);

public sealed record MatchingRuns(IReadOnlyList<RunSummary> Comparable, IReadOnlyList<LeftOutRun> Excluded, string Description);

/// <summary>Loads saved traces, summarises them and decides which runs may be compared with each other.</summary>
public static class RunStore
{
    public const string DefaultLoad = "Idle";

    public static readonly IReadOnlyList<string> Loads = [DefaultLoad, "Desktop", "Gaming"];

    public static string LoadOf(TraceMetadata metadata) => string.IsNullOrWhiteSpace(metadata.Load) ? DefaultLoad : metadata.Load.Trim();

    public static string DeviceKey(string? deviceName) =>
        string.IsNullOrWhiteSpace(deviceName) ? "(unknown device)" :
            Regex.Replace(Regex.Replace(deviceName.Trim(), @"^Mouse\s*#\d+\s*", "",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), @"\s+", " ");

    public static bool IsSynthetic(TraceMetadata metadata) =>
        string.Equals(metadata.Label, "synthetic", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(metadata.Label, "showcase", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(metadata.Label, "demo", StringComparison.OrdinalIgnoreCase) ||
        DeviceKey(metadata.DeviceName).StartsWith("Synthetic", StringComparison.OrdinalIgnoreCase);

    public static RunSummary Summarize(string path, TraceData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        DeliveryStats metrics = data.Analyze();
        RunIssue flags = RunIssues.Find(data, metrics);
        ScoreResult score = Scoring.Timing(metrics, flags, data.Metadata.TargetRateHz);

        return new RunSummary
        {
            Path = path,
            Metadata = data.Metadata,
            Metrics = metrics,
            Score = score,
            Flags = flags,
            Synthetic = IsSynthetic(data.Metadata),
            LongestLateMs = metrics.LateReports.Where(l => l.Moving).Select(l => (double?)l.IntervalMs).Max(),
        };
    }

    private static readonly RunSummaryCache Cache = new();

    public static IReadOnlyList<RunSummary> LoadDirectory(string directory, CancellationToken token = default) =>
        Cache.Load(directory, token);

    public static Task<IReadOnlyList<RunSummary>> LoadDirectoryAsync(string directory, CancellationToken token = default) =>
        Task.Run(() => Cache.Load(directory, token), token);

    public static string? Eligibility(RunSummary run)
    {
        if (run.Synthetic) return "synthetic trace";
        if (run.DeviceName.Equals(TraceAnonymizer.AnonymousDeviceName, StringComparison.OrdinalIgnoreCase) ||
            run.Metadata.Label is "anonymised" or "anonymized") return "anonymous trace";
        if (run.DeviceName is "" or "(unknown device)" or "All mice") return "unknown device";
        if (run.Score.Status != ScoreStatus.Scored || (run.Flags & ~(RunIssue.BelowPortRate | RunIssue.UnusualRate)) != RunIssue.None ||
            run.Metrics.QueueErrors != 0 || run.Metrics.DamagedReports != 0 || run.Metrics.MovingReportCount == 0)
            return "invalid or limited run";
        return null;
    }

    /// <summary>
    /// Runs are only ranked against comparable runs: same device, same PC load and same declared
    /// target rate, or about the same measured rate when none was declared. Everything else is excluded with a reason. The score formula is the same for all runs.
    /// </summary>
    public static MatchingRuns Matching(RunSummary current, IEnumerable<RunSummary> all)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(all);

        var comparable = new List<RunSummary>();
        var excluded = new List<LeftOutRun>();

        string? ineligible = Eligibility(current);
        if (ineligible == null) comparable.Add(current);
        else excluded.Add(new(current.Path, ineligible));

        foreach (RunSummary other in all)
        {
            if (string.Equals(other.Path, current.Path, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string? reason = ineligible != null ? "current run ineligible" : ExclusionReason(current, other);
            if (reason is null)
            {
                comparable.Add(other);
            }
            else
            {
                excluded.Add(new LeftOutRun(other.Path, reason));
            }
        }

        // An older run cannot distinguish two serials (or revisions) sharing its display name.
        // Keep the older history accessible without pooling conflicting known devices or revisions.
        bool Multiple(Func<RunSummary, string?> select) => comparable.Select(select).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any();
        if (current.Metadata.DeviceIdentity == null && Multiple(r => r.Metadata.DeviceIdentity))
            RemoveAmbiguous(r => r.Metadata.DeviceIdentity != null);
        if (current.Metadata.UsbRevision == null && Multiple(r => r.Metadata.UsbRevision))
            RemoveAmbiguous(r => r.Metadata.UsbRevision != null);

        if (current.Metadata.UsbBcdDevice == null && Multiple(r => r.Metadata.UsbBcdDevice))
            RemoveAmbiguous(r => r.Metadata.UsbBcdDevice != null);
        if (current.Metadata.HidVersion == null && Multiple(r => r.Metadata.HidVersion))
            RemoveAmbiguous(r => r.Metadata.HidVersion != null);

        void RemoveAmbiguous(Predicate<RunSummary> match)
        {
            foreach (var run in comparable.FindAll(match)) excluded.Add(new(run.Path, "ambiguous device or revision"));
            comparable.RemoveAll(match);
        }

        var ordered = comparable.OrderByDescending(static r => r.RecordedUtc).ToList();
        string target = current.Metadata.TargetRateHz is double hz ? $"{hz:0} Hz" : $"auto, measured {current.Metrics.PeriodRateHz:0} Hz";
        string description = $"{current.DeviceName}  ·  {Revisions(current.Metadata)}  ·  {current.Load}  ·  target {target}  ·  {current.Score.Version}";
        return new MatchingRuns(ordered, excluded, description);
    }

    /// <summary>
    /// Late reports of the same mouse at the same rate, for each PC load that has a usable run. Far fewer of them with a
    /// game running than on an idle PC fit with CPU cores that sleep. They are no proof of it.
    /// </summary>
    public static IReadOnlyList<LoadLate> LateByLoad(RunSummary current, IReadOnlyCollection<RunSummary> all)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(all);
        var result = new List<LoadLate>();
        foreach (string load in Loads)
        {
            var like = current with { Metadata = current.Metadata with { Load = load } };
            var late = Matching(like, all.Where(r => r.Load == load)).Comparable
                .Where(r => !ReferenceEquals(r, like) || current.Load == load) // the current run belongs to its own load only
                .Where(r => r.Metrics.SpanMs > 0).Select(r => r.Metrics.LateMovingCount * 10_000 / r.Metrics.SpanMs).Order().ToArray();
            if (late.Length > 0) result.Add(new(load, late.Length, (late[(late.Length - 1) / 2] + late[late.Length / 2]) / 2));
        }

        return result;
    }

    public static string Revisions(TraceMetadata metadata) =>
        $"USB REV {metadata.UsbRevision ?? "—"} · bcdDevice {metadata.UsbBcdDevice ?? "—"} · HID {metadata.HidVersion ?? "—"}";

    private static string? ExclusionReason(RunSummary current, RunSummary other)
    {
        string? eligibility = Eligibility(other);
        if (eligibility is "synthetic trace" or "anonymous trace" or "unknown device") return eligibility;
        bool identified = current.Metadata.DeviceIdentity != null && other.Metadata.DeviceIdentity != null;
        if (!string.Equals(identified ? other.DeviceKey : other.DeviceName,
            identified ? current.DeviceKey : current.DeviceName, StringComparison.OrdinalIgnoreCase))
            return "different device";
        if (current.Metadata.UsbRevision is string revision && other.Metadata.UsbRevision is string otherRevision &&
            !string.Equals(revision, otherRevision, StringComparison.OrdinalIgnoreCase))
            return $"different USB revision ({otherRevision} → {revision})";

        if (current.Metadata.UsbBcdDevice is string bcd && other.Metadata.UsbBcdDevice is string oldBcd &&
            !string.Equals(bcd, oldBcd, StringComparison.OrdinalIgnoreCase))
            return $"USB bcdDevice ({oldBcd} → {bcd})";
        if (current.Metadata.HidVersion is string hid && other.Metadata.HidVersion is string oldHid &&
            !string.Equals(hid, oldHid, StringComparison.OrdinalIgnoreCase))
            return $"HID REV ({oldHid} → {hid})";

        if (!string.Equals(other.Load, current.Load, StringComparison.OrdinalIgnoreCase))
        {
            return "different PC load";
        }

        if (other.Metadata.TargetRateHz != current.Metadata.TargetRateHz)
        {
            return "different target rate";
        }

        if (current.Metadata.TargetRateHz == null && !SameRate(current.Metrics.PeriodRateHz, other.Metrics.PeriodRateHz))
        {
            return "different measured rate";
        }

        return eligibility;
    }

    /// <summary>A run without a period says nothing about its rate. It is left out for that reason instead.</summary>
    internal static bool SameRate(double a, double b) =>
        a <= 0 || b <= 0 || Math.Abs(a - b) <= RunIssues.RateTolerance * Math.Min(a, b);
}
