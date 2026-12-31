using System.Text.Json.Serialization;

namespace PulseLab.Core;

/// <summary>The three parts of a test. Going back to the start shows whether it was the change that mattered.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TestPhase>))]
public enum TestPhase { Before, Changed, Back }

/// <summary>Saved in a run that belongs to a test. The runs are all there is, so a test survives a restart of the PC.</summary>
/// <param name="Change">One of <see cref="ChangeTest.Changes"/>.</param>
public sealed record TestMark(string Id, TestPhase Phase, string Change);

public enum TestVerdict
{
    Unfinished,

    /// <summary>Every run with the change had fewer late reports than every run without it, and not just a few less.</summary>
    Fewer,
    More,

    /// <summary>The runs with and without the change are close together.</summary>
    NoDifference,

    /// <summary>The number moved with the change, but not back again.</summary>
    NotUndone,

    /// <summary>The runs differ too much from each other.</summary>
    Unsure,

    /// <summary>Runs were deleted, so the parts can no longer be compared.</summary>
    Incomplete,
}

/// <summary>Why a run does not count. It has to be repeated.</summary>
public enum TestRefusal { None, Doubtful, OtherMouse, OtherRate }

public sealed record TestRun(RunSummary Run, TestPhase Phase, TestRefusal Refusal)
{
    public bool Counts => Refusal == TestRefusal.None;
    public int Late => Run.Metrics.LateMovingCount;
}

/// <summary>
/// Did a change help? Three runs as things are, three with the change, three after it was undone.
/// The late reports of all nine decide. See docs/diagnostics.md.
/// </summary>
public sealed record ChangeTest(string Id, string Change, IReadOnlyList<TestRun> Runs)
{
    public const int RunsPerPhase = 3;
    public const int TotalRuns = 3 * RunsPerPhase;

    /// <summary>Runs this close together show that a change does not matter much: a quarter of the usual number, or five late reports.</summary>
    private const double CloseShare = .25, CloseCount = 5;

    /// <summary>What can be changed, from harmless to risky.</summary>
    public static readonly IReadOnlyList<string> Changes = ["Receiver", "Port", "Power", "Driver", "Interrupts", "Bios", "Other"];

    /// <summary>The run that the others have to match.</summary>
    public RunSummary? First => Runs.FirstOrDefault(r => r.Counts)?.Run;

    public IReadOnlyList<int> Late(TestPhase phase) => [.. Runs.Where(r => r.Counts && r.Phase == phase).Select(r => r.Late)];

    /// <summary>Runs that count, in all three parts.</summary>
    public int Done => Runs.Count(r => r.Counts);

    /// <summary>The part that the next run belongs to. Null when the test is over.</summary>
    public TestPhase? Next
    {
        get
        {
            var reached = Runs.Count == 0 ? TestPhase.Before : Runs.Max(r => r.Phase);
            // An earlier part cannot be filled up later, because the PC is not as it was then.
            if (Enum.GetValues<TestPhase>().Any(p => p < reached && Late(p).Count < RunsPerPhase)) return null;
            return Late(reached).Count < RunsPerPhase ? reached : reached == TestPhase.Back ? null : reached + 1;
        }
    }

    public double Median(params TestPhase[] phases)
    {
        var late = phases.SelectMany(Late).Order().ToArray();
        return late.Length == 0 ? 0 : (late[(late.Length - 1) / 2] + late[late.Length / 2]) / 2.0;
    }

    /// <summary>Runs with the change less runs without it: the smallest and the largest difference between any two.</summary>
    public (int Low, int High) Difference
    {
        get
        {
            int[] with = [.. Late(TestPhase.Changed)], without = [.. Late(TestPhase.Before), .. Late(TestPhase.Back)];
            return with.Length == 0 || without.Length == 0 ? (0, 0) : (with.Min() - without.Max(), with.Max() - without.Min());
        }
    }

    public TestVerdict Verdict
    {
        get
        {
            if (Next != null) return TestVerdict.Unfinished;
            if (Enum.GetValues<TestPhase>().Any(p => Late(p).Count < RunsPerPhase)) return TestVerdict.Incomplete;

            // Few late reports come and go by chance, so a step from 4 to 1 is nothing, even if all nine runs agree on it.
            var (low, high) = Difference;
            double without = Median(TestPhase.Before, TestPhase.Back), close = Math.Max(CloseCount, CloseShare * without);
            if (-low <= close && high <= close) return TestVerdict.NoDifference;

            // If the change did nothing, the three runs with it would be the lowest three of nine in 1 of 84 tests.
            if (high < 0 || low > 0)
                return Math.Abs(Median(TestPhase.Changed) - without) <= close ? TestVerdict.NoDifference : high < 0 ? TestVerdict.Fewer : TestVerdict.More;
            var (before, with) = (Late(TestPhase.Before), Late(TestPhase.Changed));
            return with.Max() < before.Min() || with.Min() > before.Max() ? TestVerdict.NotUndone : TestVerdict.Unsure;
        }
    }

    /// <summary>All tests among these runs, the newest first.</summary>
    public static IReadOnlyList<ChangeTest> Find(IEnumerable<RunSummary> runs) =>
        [.. runs.Where(r => r.Metadata.Test != null).GroupBy(r => r.Metadata.Test!.Id)
            .Select(g => Build(g.OrderBy(r => r.RecordedUtc).ToArray())).OrderByDescending(t => t.Runs[^1].Run.RecordedUtc)];

    /// <summary>Those that ran to the end with a mouse of this name. Another port can change its code, but not its name.</summary>
    public static IEnumerable<ChangeTest> Finished(IEnumerable<RunSummary> runs, string mouse) =>
        Find(runs).Where(t => t.Next == null && t.Verdict != TestVerdict.Incomplete && t.First!.DeviceName.Equals(mouse, StringComparison.OrdinalIgnoreCase));

    private static ChangeTest Build(RunSummary[] runs)
    {
        var first = runs.FirstOrDefault(Reliable);
        var mark = runs[0].Metadata.Test!;
        return new(mark.Id, mark.Change, [.. runs.Select(r => new TestRun(r, r.Metadata.Test!.Phase,
            !Reliable(r) ? TestRefusal.Doubtful
            // Another port can give the same mouse another identity. Its model stays the same.
            : !r.DeviceName.Equals(first!.DeviceName, StringComparison.OrdinalIgnoreCase) ? TestRefusal.OtherMouse
            : !RunStore.SameRate(r.Metrics.PeriodRateHz, first.Metrics.PeriodRateHz) ? TestRefusal.OtherRate
            : TestRefusal.None))]);
    }

    private static bool Reliable(RunSummary run) => run.Score.Status == ScoreStatus.Scored && run.Metrics.MovingReportCount > 0;
}
