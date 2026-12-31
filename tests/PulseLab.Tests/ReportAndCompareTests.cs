using System.Text;
using PulseLab.Core;

namespace PulseLab.Tests;

public class ReportAndCompareTests
{
    private const long Freq = SyntheticTrace.DefaultQpcFrequency;

    [Fact]
    public void SlowMotion_IsFlagged_WhenPointerCountsAreBelowTargetNeeds()
    {
        DeliveryStats steady = DeliveryAnalysis.Run(SyntheticTrace.GenerateMouse(1000, 2, SyntheticProfile.Steady), Freq);

        // 1000 Hz test with 10 counts per report -> 10,000 counts/s.
        Assert.False(RunIssues.Find(steady, 1000).HasFlag(RunIssue.SlowHand));
        Assert.False(RunIssues.Find(steady, 8000).HasFlag(RunIssue.SlowHand)); // 0.75 * 8000 = 6000
        Assert.True(RunIssues.Find(steady, 16000).HasFlag(RunIssue.SlowHand));  // 0.75 * 16000 = 12000
        Assert.False(RunIssues.Find(steady, 250).HasFlag(RunIssue.SlowHand));   // below the 500 Hz gate

        InputEvent[] idle = Enumerable.Range(0, 40).Select(i => new InputEvent(1000 + (i * 10_000L), 0, 0, 0, 0, StampKind.Own, InputSource.Mouse, i, 0, 1)).ToArray();
        DeliveryStats idleMetrics = DeliveryAnalysis.Run(idle, Freq);
        Assert.Equal(0, idleMetrics.CountsPerSecond);
        Assert.True(RunIssues.Find(idleMetrics, 1000).HasFlag(RunIssue.SlowHand));
    }

    [Fact]
    public void TraceFile_V1_IsStillReadable()
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(0x42414C50u);          // magic
            writer.Write((byte)1);              // version 1
            writer.Write((byte)0);              // flags: uncompressed
            writer.Write((byte)0);              // event kind mouse
            writer.Write((byte)0);              // reserved
            writer.Write(Freq);                 // qpc
            writer.Write(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero).UtcTicks);
            writer.Write(2);                    // event count
            writer.Write(5000L);                // capture duration ticks
            writer.Write(0);                    // queue errors
            writer.Write(0);                    // damaged reports
            writer.Write(0);                    // overflow
            string json = "{\"DeviceName\":\"Old Mouse\",\"DeviceId\":0,\"TargetRateHz\":1000,\"Label\":\"old\",\"AppVersion\":\"0.1.0\",\"CreatedUtc\":\"2026-12-01T10:00:00+00:00\"}";
            byte[] metadata = Encoding.UTF8.GetBytes(json);
            writer.Write(metadata.Length);
            writer.Write(metadata);

            for (int i = 0; i < 2; i++)
            {
                writer.Write(2000L + (i * 10_000L));
                writer.Write(0);
                writer.Write(7);
                writer.Write(3);
                writer.Write((ushort)0);
                writer.Write((byte)StampKind.Own);
                writer.Write((byte)InputSource.Mouse);
                writer.Write(i);
                writer.Write((byte)0);
                writer.Write((byte)1);
            }
        }

        stream.Position = 0;
        TraceData data = TraceFile.Read(stream);

        Assert.Equal("Old Mouse", data.Metadata.DeviceName);
        Assert.Equal(2, data.Events.Count);
        Assert.Equal(7, data.Events[0].Dx);
        Assert.Equal(0, data.Events[0].WheelDelta);
        Assert.Equal(0u, data.Events[0].RawButtons);
        Assert.Equal(5000L, data.CaptureDurationTicks);
    }

    [Fact]
    public void TraceFile_V2_PreservesWheelAndRawButtons()
    {
        InputEvent[] events =
        [
            new(1000, 0, 5, -2, InputEvent.Wheel, StampKind.Own, InputSource.Mouse, 0, 0, 1, WheelDelta: 120, RawButtons: 0x20),
            new(2000, 0, 0, 0, InputEvent.Button4Down, StampKind.Own, InputSource.Mouse, 1, 0, 1, WheelDelta: 0, RawButtons: 0x40),
        ];

        using var stream = new MemoryStream();
        TraceFile.Write(stream, new TraceMetadata { DeviceName = "Wheel Mouse", CreatedUtc = DateTimeOffset.UtcNow }, Freq, events);
        stream.Position = 0;
        TraceData data = TraceFile.Read(stream);

        Assert.Equal(2, data.Events.Count);
        Assert.Equal(120, data.Events[0].WheelDelta);
        Assert.Equal(0x20u, data.Events[0].RawButtons);
        Assert.Equal(InputEvent.Wheel, data.Events[0].Buttons);
        Assert.Equal(0x40u, data.Events[1].RawButtons);
        Assert.Equal(InputEvent.Button4Down, data.Events[1].Buttons);
    }

    [Fact]
    public void Matching_ExcludesRunsWithDifferentDeviceLoadTargetOrSynthetic()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"pulselab-matching-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var events = SyntheticTrace.GenerateMouse(1000, 10, SyntheticProfile.Steady);
            DateTimeOffset start = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

            string current = Write(dir, "a-current.plab", "Mouse A", "Idle", 1000, start, events);
            string same = Write(dir, "b-same.plab", "Mouse A", "Idle", 1000, start.AddMinutes(5), events);
            string otherDevice = Write(dir, "c-other.plab", "Mouse B", "Idle", 1000, start.AddMinutes(6), events);
            string otherLoad = Write(dir, "d-load.plab", "Mouse A", "Gaming", 1000, start.AddMinutes(7), events);
            string otherTarget = Write(dir, "e-target.plab", "Mouse A", "Idle", 8000, start.AddMinutes(8), events);
            string synthetic = Write(dir, "f-synth.plab", "Mouse A", "Idle", 1000, start.AddMinutes(9), events, label: "synthetic");

            IReadOnlyList<RunSummary> all = RunStore.LoadDirectory(dir);
            Assert.Equal(6, all.Count);

            RunSummary currentSummary = all.Single(r => r.Path == current);
            MatchingRuns matching = RunStore.Matching(currentSummary, all);

            Assert.Equal(2, matching.Comparable.Count);
            Assert.Contains(matching.Comparable, r => r.Path == current);
            Assert.Contains(matching.Comparable, r => r.Path == same);
            Assert.Equal(4, matching.Excluded.Count);
            Assert.Contains(matching.Excluded, e => e.Path == otherDevice && e.Reason == "different device");
            Assert.Contains(matching.Excluded, e => e.Path == otherLoad && e.Reason == "different PC load");
            Assert.Contains(matching.Excluded, e => e.Path == otherTarget && e.Reason == "different target rate");
            Assert.Contains(matching.Excluded, e => e.Path == synthetic && e.Reason == "synthetic trace");
            Assert.Contains("Mouse A", matching.Description);
            Assert.Contains("1000 Hz", matching.Description);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void AutoRunsAreComparedOnlyAtAboutTheSameMeasuredRate()
    {
        static RunSummary Run(string name, double rate, double? target = null) => RunStore.Summarize(name, new TraceData
        {
            Metadata = new TraceMetadata { DeviceName = "Mouse A", TargetRateHz = target, Load = "Idle", Label = "live-10s", CreatedUtc = DateTimeOffset.UnixEpoch },
            QpcFrequency = Freq,
            Events = SyntheticTrace.GenerateMouse(rate, 2, SyntheticProfile.Steady),
        });
        RunSummary current = Run("current", 1000);
        RunSummary[] all = [current, Run("near", 1200), Run("far", 1300), Run("fast", 8000), Run("declared", 1000, 1000)];

        MatchingRuns matching = RunStore.Matching(current, all);
        Assert.Equal(["current", "near"], matching.Comparable.Select(r => r.Path).Order());
        Assert.Equal(["far", "fast"], matching.Excluded.Where(e => e.Reason == "different measured rate").Select(e => e.Path));
        Assert.Contains(matching.Excluded, e => e.Path == "declared" && e.Reason == "different target rate");
        Assert.Contains("auto, measured 1000 Hz", matching.Description);

        // The rule gives the same answer from either side.
        Assert.DoesNotContain(RunStore.Matching(all[2], all).Comparable, r => r.Path == "current");
        Assert.Equal(1, Assert.Single(RunStore.LateByLoad(all[3], all)).Runs);
        Assert.All(matching.Excluded, e => Assert.NotEqual(e.Reason, ResultText.Reason(e.Reason)));
    }

    [Fact]
    public void LateByLoad_ComparesOneMouseAcrossLoads()
    {
        var steady = SyntheticTrace.GenerateMouse(1000, 10, SyntheticProfile.Steady);
        InputEvent[] Late(int gaps) => [.. steady.Select((e, i) => e with { Ticks = e.Ticks + Math.Min(gaps, i / 1000) * Freq / 200 })];
        RunSummary Run(string name, string load, int gaps, string mouse = "Mouse A", double target = 1000) => RunStore.Summarize(name, new TraceData
        {
            Metadata = new TraceMetadata { DeviceName = mouse, TargetRateHz = target, Load = load, Label = "live-10s", CreatedUtc = DateTimeOffset.UnixEpoch },
            QpcFrequency = Freq,
            Events = Late(gaps),
        });
        RunSummary current = Run("current", "Idle", 6);
        RunSummary[] all = [current, Run("idle", "Idle", 4), Run("game", "Gaming", 1), Run("other mouse", "Gaming", 9, "Mouse B"), Run("other rate", "Gaming", 9, target: 8000)];
        Assert.Equal(6, current.Metrics.LateMovingCount);

        var loads = RunStore.LateByLoad(current, all);
        Assert.Equal([("Idle", 2), ("Gaming", 1)], loads.Select(l => (l.Load, l.Runs)));
        Assert.Equal(5, loads[0].Late, 1);
        Assert.Equal(1, loads[1].Late, 1);
        Assert.Equal(["Idle", "Gaming"], RunStore.LateByLoad(all[2], all).Select(l => l.Load));
        Assert.Equal(["Idle"], RunStore.LateByLoad(current, [current]).Select(l => l.Load));
    }

    [Fact]
    public void Report_ContainsFactsScoreAndValidity()
    {
        TraceData data = new()
        {
            Metadata = new TraceMetadata { DeviceName = "Report Mouse", TargetRateHz = 1000, Label = "live-10s", AppVersion = "0.3.0", CreatedUtc = new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero), Load = "Desktop" },
            QpcFrequency = Freq,
            Events = SyntheticTrace.GenerateMouse(1000, 10, SyntheticProfile.Dropping),
        };
        RunSummary run = RunStore.Summarize("report.plab", data);

        string markdown = RunReport.BuildMarkdown(data, run.Metrics, run.Score, run.Flags);
        Assert.Contains("# PulseLab report", markdown);
        Assert.Contains("Report Mouse", markdown);
        Assert.Contains("Desktop", markdown);
        Assert.Contains($"**Score:** {run.Score.Score:0.0} / 10  ({Scoring.TimingVersion})", markdown);
        Assert.Contains("| Late, over 2 intervals | 99 |", markdown);
        Assert.Contains("| Late while moving | 99 |", markdown);
        Assert.Contains("| Late around a pause | 0 |", markdown);
        Assert.Contains("| Late reports | 99 | -2.86 |", markdown);
        Assert.Contains("It says nothing about the time inside the mouse", markdown);

        string csv = RunReport.BuildSummaryCsv(run.Metrics, run.Score, run.Flags);
        Assert.Contains($"score,version,{Scoring.TimingVersion}", csv);
        Assert.Contains("delivery,late,99", csv);
        Assert.Contains("delivery,late_moving,99", csv);
        Assert.Contains("delivery,late_paused,0", csv);
        Assert.Contains("delivery,period_rate_hz,1000.00", csv);
        Assert.Contains("score_part,Late reports,-2.858", csv);
    }

    private static string Write(string dir, string name, string device, string load, double target, DateTimeOffset created, IReadOnlyList<InputEvent> events, string label = "live-10s")
    {
        string path = Path.Combine(dir, name);
        TraceFile.WriteToFile(path, new TraceMetadata { DeviceName = device, TargetRateHz = target, Load = load, Label = label, AppVersion = "0.3.0", CreatedUtc = created }, Freq, events);
        return path;
    }
}
