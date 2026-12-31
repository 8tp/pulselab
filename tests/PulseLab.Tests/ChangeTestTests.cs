using PulseLab.Core;

namespace PulseLab.Tests;

public class ChangeTestTests
{
    private const long Freq = SyntheticTrace.DefaultQpcFrequency;
    private static readonly DateTimeOffset Start = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

    // The verdict reads only the summaries, so one recording serves all runs.
    private static readonly RunSummary Clean = RunStore.Summarize("run.plab", new TraceData
    {
        Metadata = new TraceMetadata { DeviceName = "Mouse #1 VID_0001 PID_0002", TargetRateHz = 1000, Label = "live-10s" },
        QpcFrequency = Freq,
        Events = SyntheticTrace.GenerateMouse(1000, 1, SyntheticProfile.Steady),
    });

    private static RunSummary Run(TestPhase phase, int late, int minute, string id = "a") => Clean with
    {
        Path = $"{id}-{minute}.plab",
        Metadata = Clean.Metadata with { CreatedUtc = Start.AddMinutes(minute), Test = new(id, phase, "Port") },
        Metrics = Clean.Metrics with { LateCount = late, LatePausedCount = 0 },
    };

    private static ChangeTest Test(params int[] late) =>
        ChangeTest.Find(late.Select((n, i) => Run((TestPhase)(i / ChangeTest.RunsPerPhase), n, i)).Reverse())[0];

    [Theory]
    [InlineData(TestVerdict.Fewer, 520, 480, 510, 240, 260, 250, 500, 530, 490)]
    [InlineData(TestVerdict.Fewer, 12, 13, 11, 2, 3, 1, 13, 12, 14)]
    [InlineData(TestVerdict.Fewer, 6, 6, 7, 0, 0, 0, 6, 7, 6)]
    [InlineData(TestVerdict.More, 240, 260, 250, 520, 480, 510, 270, 230, 250)]
    [InlineData(TestVerdict.NoDifference, 520, 480, 510, 500, 530, 490, 500, 515, 505)]
    [InlineData(TestVerdict.NoDifference, 0, 0, 0, 0, 0, 0, 0, 0, 0)]
    [InlineData(TestVerdict.NoDifference, 2, 5, 3, 1, 4, 2, 3, 5, 2)]
    [InlineData(TestVerdict.NoDifference, 4, 3, 4, 1, 0, 1, 4, 4, 3)] // All nine agree, but on almost nothing.
    [InlineData(TestVerdict.NoDifference, 1, 0, 1, 4, 3, 4, 0, 1, 1)]
    [InlineData(TestVerdict.NoDifference, 500, 510, 505, 480, 490, 380, 500, 505, 515)] // Lower throughout, by 20 in 500.
    [InlineData(TestVerdict.NotUndone, 520, 480, 510, 240, 260, 250, 245, 255, 235)] // Something else got better.
    [InlineData(TestVerdict.NotUndone, 100, 110, 105, 300, 310, 290, 320, 100, 110)]
    [InlineData(TestVerdict.Unsure, 386, 1139, 668, 300, 900, 350, 420, 980, 700)]
    [InlineData(TestVerdict.Unsure, 500, 510, 505, 300, 310, 505, 500, 505, 515)] // One run disagrees. That is no proof of "no difference".
    public void NineRunsDecide(TestVerdict expected, params int[] late)
    {
        var test = Test(late);
        Assert.Equal(expected, test.Verdict);
        Assert.Equal((null, 9), (test.Next, test.Done));

        // The order inside a part does not matter.
        Assert.Equal(expected, Test([.. late.Chunk(3).SelectMany(part => part.Reverse())]).Verdict);
    }

    /// <summary>Who moves the mouse for a shorter time gets fewer late reports. The least that a run needs to count must not look like an effect.</summary>
    [Theory]
    [InlineData(5)]
    [InlineData(20)]
    [InlineData(35)]
    [InlineData(200)]
    [InlineData(1000)]
    public void MovingLessIsNoEffect(int full)
    {
        int brief = (int)(full * RunIssues.MovingShare);
        Assert.Equal(TestVerdict.NoDifference, Test(full, full, full, brief, brief, brief, full, full, full).Verdict);
        Assert.Equal(TestVerdict.NoDifference, Test(brief, brief, brief, full, full, full, brief, brief, brief).Verdict);
    }

    /// <summary>If a change does nothing, every order of the nine runs is as likely as any other.</summary>
    [Fact]
    public void ChanceAloneSaysFewerInOneOf84Tests()
    {
        int orders = 0, fewer = 0, more = 0;
        for (int a = 0; a < 9; a++)
        for (int b = a + 1; b < 9; b++)
        for (int c = b + 1; c < 9; c++)
        {
            var with = new[] { a, b, c };
            var without = Enumerable.Range(0, 9).Except(with).ToArray();
            var verdict = Test([.. new[] { without[..3], with, without[3..] }.SelectMany(part => part).Select(place => place * 100)]).Verdict;
            (orders, fewer, more) = (orders + 1, fewer + (verdict == TestVerdict.Fewer ? 1 : 0), more + (verdict == TestVerdict.More ? 1 : 0));
        }

        Assert.Equal((84, 1, 1), (orders, fewer, more));
    }

    [Fact]
    public void TheNumbersBehindAVerdict()
    {
        var test = Test(520, 480, 510, 240, 260, 250, 500, 530, 490);
        Assert.Equal(505, test.Median(TestPhase.Before, TestPhase.Back));
        Assert.Equal(250, test.Median(TestPhase.Changed));
        Assert.Equal((-290, -220), test.Difference);
    }

    [Fact]
    public void ThePartsComeOneAfterTheOther()
    {
        var runs = new List<RunSummary>();
        var reached = new List<TestPhase?>();
        for (int i = 0; i < 9; i++)
        {
            var next = i == 0 ? TestPhase.Before : ChangeTest.Find(runs)[0].Next;
            reached.Add(next);
            runs.Add(Run(next!.Value, 5, i));
        }

        Assert.Equal([TestPhase.Before, TestPhase.Before, TestPhase.Before, TestPhase.Changed, TestPhase.Changed, TestPhase.Changed,
            TestPhase.Back, TestPhase.Back, TestPhase.Back], reached);
        Assert.Null(ChangeTest.Find(runs)[0].Next);
        Assert.Equal(TestVerdict.Unfinished, ChangeTest.Find(runs[..8])[0].Verdict);

        // A deleted run of an earlier part cannot be made up for.
        var gap = ChangeTest.Find([runs[0], .. runs[2..5]])[0];
        Assert.Equal((null, TestVerdict.Incomplete), (gap.Next, gap.Verdict));
    }

    [Fact]
    public void RunsThatCannotBeComparedAreRepeated()
    {
        RunSummary fine = Run(TestPhase.Before, 5, 1);
        RunSummary[] runs =
        [
            Run(TestPhase.Before, 5, 0) with { Score = Clean.Score with { Status = ScoreStatus.Limited } },
            fine,
            fine with { Path = "2", Metadata = fine.Metadata with { CreatedUtc = Start.AddMinutes(2), DeviceName = "Mouse #1 VID_0001 PID_0003" } },
            fine with { Path = "3", Metadata = fine.Metadata with { CreatedUtc = Start.AddMinutes(3) }, Metrics = fine.Metrics with { PeriodRateHz = 2000 } },
            fine with { Path = "4", Metadata = fine.Metadata with { CreatedUtc = Start.AddMinutes(4), DeviceName = "Mouse #4 VID_0001 PID_0002", DeviceIdentity = "after a move to another port" } },
        ];
        var test = ChangeTest.Find(runs)[0];
        Assert.Equal([TestRefusal.Doubtful, TestRefusal.None, TestRefusal.OtherMouse, TestRefusal.OtherRate, TestRefusal.None], test.Runs.Select(r => r.Refusal));
        Assert.Equal((2, TestPhase.Before, fine), (test.Done, test.Next, test.First));
    }

    [Fact]
    public void TestsAreKeptApartAndTheNewestComesFirst()
    {
        RunSummary[] runs = [Clean, Run(TestPhase.Before, 1, 0, "old"), Run(TestPhase.Before, 2, 5, "new"), Run(TestPhase.Before, 3, 1, "old")];
        Assert.Equal([("new", 1), ("old", 2)], ChangeTest.Find(runs).Select(t => (t.Id, t.Runs.Count)));
    }

    [Fact]
    public void ATestCountsOnlyForItsOwnMouse()
    {
        RunSummary[] Nine(string id, string mouse, int minute) => [.. Enumerable.Range(0, 9).Select(i => Run((TestPhase)(i / 3), 5, minute + i, id))
            .Select(r => r with { Metadata = r.Metadata with { DeviceName = mouse } })];
        RunSummary[] runs = [.. Nine("a", "Mouse #1 A", 0), .. Nine("b", "Mouse #2 B", 20), .. Nine("later", "Mouse #3 A", 40)[..8], .. Nine("again", "Mouse #4 a", 60)];
        Assert.Equal(["again", "a"], ChangeTest.Finished(runs, "A").Select(t => t.Id));
        Assert.Equal("b", Assert.Single(ChangeTest.Finished(runs, "B")).Id);
        Assert.Empty(ChangeTest.Finished(runs, "C"));
    }

    [Fact]
    public void TheMarkIsSavedWithTheRunAndLeftOutOfAnonymousTraces()
    {
        var mark = new TestMark("a", TestPhase.Changed, "Bios");
        using var stream = new MemoryStream();
        TraceFile.Write(stream, new TraceMetadata { DeviceName = "Mouse", Test = mark }, Freq, SyntheticTrace.GenerateMouse(1000, 1, SyntheticProfile.Steady));
        stream.Position = 0;
        var data = TraceFile.Read(stream);
        Assert.Equal(mark, data.Metadata.Test);
        Assert.Null(TraceAnonymizer.Anonymize(data).Metadata.Test);
    }

    [Fact]
    public void EveryStateHasWordsInEveryLanguage()
    {
        ChangeTest[] tests =
        [
            new("a", "Port", []), Test(1), Test(1, 1, 1), Test(1, 1, 1, 0), Test(1, 1, 1, 0, 0, 0), Test(1, 1, 1, 0, 0, 0, 1),
            Test(90, 90, 90, 1, 1, 1, 90, 90, 90), Test(1, 1, 1, 90, 90, 90, 1, 1, 1), Test(1, 1, 1, 1, 1, 1, 1, 1, 1),
            Test(90, 90, 90, 1, 1, 1, 1, 1, 1), Test(1, 90, 90, 90, 1, 1, 1, 1, 1),
        ];
        Assert.Equal(Enum.GetValues<TestVerdict>().Where(v => v != TestVerdict.Incomplete), tests.Select(t => t.Verdict).Distinct().Order());
        try
        {
            foreach (string code in Loc.Languages.Select(l => l.Code).Append(Loc.PseudoCode))
            {
                Loc.SetLanguage(code);
                Assert.Equal(ChangeTest.Changes.Count, ChangeTest.Changes.Select(TestText.Change).Distinct().Count());
                foreach (var test in tests)
                {
                    string all = TestText.Title(test) + TestText.Detail(test) + TestText.Tip(test);
                    Assert.DoesNotContain("{", all);
                    Assert.DoesNotMatch(@"test\.\w", all); // a key without a text
                }
            }

            Loc.SetLanguage("en");
            Assert.Equal(["Record three runs as things are", "Before: 1 / 3", "Make the change now, then record three runs", "With the change: 1 / 3",
                "Undo the change now, then record three runs", "Changed back: 1 / 3", "Fewer late reports with the change", "More late reports with the change",
                "No difference found", "Cannot tell", "Cannot tell"], tests.Select(TestText.Title));
        }
        finally { Loc.SetLanguage("en"); }
    }
}
