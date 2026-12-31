using PulseLab.Core;

namespace PulseLab.Tests;

public class InterruptTests
{
    private const long Freq = 10_000_000; // 10 MHz: 10,000 ticks = 1 ms

    private static InterruptSample S(int cpu, long ticks, InterruptEventKind kind, string driver, ulong routine = 0x1000, byte vector = 0) =>
        new(cpu, ticks, kind, routine, driver, vector);

    [Theory]
    [InlineData(50, InterruptEventKind.Isr, 24)]
    [InlineData(67, InterruptEventKind.Isr, 20)]
    [InlineData(66, InterruptEventKind.ThreadedDpc, 16)]
    [InlineData(68, InterruptEventKind.Dpc, 16)]
    [InlineData(69, InterruptEventKind.TimerDpc, 16)]
    public void DecodesPerfInfoX64(int opcode, InterruptEventKind kind, int size)
    {
        byte[] payload = Convert.FromHexString("3412000000000000" + "30D8AC0B04F8FFFF" + "01520100" + "0C000000");
        Assert.True(PerfInfoEvent.TryDecodeX64((byte)opcode, 2, payload.AsSpan(0, size), out var record));
        Assert.Equal(kind, record.Kind);
        Assert.Equal(0x1234, record.InitialTime);
        Assert.Equal(0xFFFFF8040BACD830UL, record.Routine);
        Assert.Equal(kind == InterruptEventKind.Isr ? 0x152 : 0, record.Vector);
    }

    [Fact]
    public void DecoderRejectsUnknownAndShortEventsAndSkipsLegacyVector()
    {
        Assert.False(PerfInfoEvent.TryDecodeX64(50, 2, new byte[15], out _));
        Assert.False(PerfInfoEvent.TryDecodeX64(51, 2, new byte[24], out _));
        Assert.True(PerfInfoEvent.TryDecodeX64(67, 1, Enumerable.Repeat((byte)1, 20).ToArray(), out var legacy));
        Assert.Equal(0, legacy.Vector);
    }

    [Fact]
    public void FindingsRespectTheConfiguredUsbList()
    {
        var samples = new[] { S(0, 40_000, InterruptEventKind.Isr, "VendorHci.sys") };
        InterruptReport report = InterruptAnalysis.Build(samples, Freq, 1, 4, ["vendorhci"]);
        Assert.Equal(3, report.SchemaVersion);
        Assert.Contains(report.Findings, f => f.Id == "usb-stack" && f.Detail.Contains("100.0%"));
        Assert.DoesNotContain(report.Findings, f => f.Id == "busy-driver" && f.Level == InterruptFindingLevel.Warn);
    }

    private static InterruptReport BuildDefault()
    {
        var samples = new List<InterruptSample>
        {
            S(2, 20_000, InterruptEventKind.Dpc, "dxgkrnl.sys", 0xFFFFF8040BACD830),
            S(2, 10_000, InterruptEventKind.Dpc, "dxgkrnl.sys", 0xFFFFF8040BACD830),
            S(3, 5_000, InterruptEventKind.Dpc, "nvlddmkm.sys", 0xFFFFF8042770F460),
            S(7, 1_000, InterruptEventKind.Isr, "usbxhci.sys", 0xFFFFF8040C1A89C0, 0x51),
            S(7, 2_000, InterruptEventKind.Dpc, "usbhub3.sys", 0xFFFFF8040C1B0000),
        };

        return InterruptAnalysis.Build(
            samples,
            Freq,
            durationSeconds: 10.0,
            logicalProcessors: 16,
            collectedUtc: new DateTimeOffset(2026, 12, 29, 20, 10, 0, TimeSpan.Zero),
            currentPlacement: "Windows default");
    }

    [Fact]
    public void AggregatesDriversCpusAndTotals()
    {
        InterruptReport report = BuildDefault();

        Assert.Equal(4, report.DpcCount);
        Assert.Equal(1, report.IsrCount);
        Assert.Equal(3.7, report.TotalDpcMs, 3);
        Assert.Equal(0.1, report.TotalIsrMs, 3);
        Assert.Equal(3.8, report.TotalMs, 3);
        Assert.Equal(2.0, report.MaxEventMs, 3);
        Assert.Equal(16, report.LogicalProcessors);
        Assert.Equal(16, report.Cpus.Count);

        Assert.Equal(["dxgkrnl.sys", "nvlddmkm.sys", "usbhub3.sys", "usbxhci.sys"], report.Drivers.Select(d => d.Driver));
        InterruptDriverStat top = report.Drivers[0];
        Assert.Equal(2, top.DpcCount);
        Assert.Equal(0, top.IsrCount);
        Assert.Equal(3.0, top.TotalMs, 3);
        Assert.Equal(2.0, top.MaxMs, 3);
        Assert.Equal(3.0 / 3.8, top.ShareOfTotal, 3);
        Assert.Contains("0xFFFFF8040BACD830", top.Routines);

        InterruptDriverStat usbIsr = report.Drivers.Single(d => d.Driver == "usbxhci.sys");
        Assert.Equal(1, usbIsr.IsrCount);
        Assert.Equal(0, usbIsr.DpcCount);

        InterruptCpuStat cpu2 = report.Cpus[2];
        Assert.Equal(3.0, cpu2.TotalMs, 3);
        Assert.Equal(2, cpu2.DpcCount);
        InterruptCpuStat cpu7 = report.Cpus[7];
        Assert.Equal(0.3, cpu7.TotalMs, 3);
        Assert.Equal(1, cpu7.IsrCount);
    }

    [Fact]
    public void InterruptedTimeCountsForTheInnerRoutineOnly()
    {
        static InterruptSample At(int cpu, double fromMs, double toMs, InterruptEventKind kind, string driver) =>
            new(cpu, (long)Math.Round((toMs - fromMs) * 10_000), kind, 0x1000, driver, 0, 1_000_000 + (long)Math.Round(toMs * 10_000));

        // The network routine runs for 2 ms, but a USB interrupt takes 0.5 ms of that and is stopped itself for 0.1 ms.
        InterruptSample[] nested =
        [
            At(1, 0.4, 0.5, InterruptEventKind.Isr, "hal.dll"),
            At(1, 0.2, 0.7, InterruptEventKind.Isr, "usbxhci.sys"),
            At(1, 1.0, 1.3, InterruptEventKind.Isr, "usbxhci.sys"),
            At(1, 0.0, 2.0, InterruptEventKind.Dpc, "ndis.sys"),
            At(1, 2.0, 2.4, InterruptEventKind.Dpc, "ndis.sys"), // right after it, not inside
            At(2, 0.3, 0.6, InterruptEventKind.Isr, "usbxhci.sys"), // another processor at the same time
        ];
        InterruptReport report = InterruptAnalysis.Build(nested, Freq, 1, 4);

        InterruptDriverStat Driver(string name) => report.Drivers.Single(d => d.Driver == name);
        Assert.Equal(0.1, Driver("hal.dll").TotalMs, 4);
        Assert.Equal(1.0, Driver("usbxhci.sys").TotalMs, 4);
        Assert.Equal(1.6, Driver("ndis.sys").TotalMs, 4);
        Assert.Equal(1.2, Driver("ndis.sys").MaxMs, 4);
        Assert.Equal(1.2, report.MaxEventMs, 4);
        Assert.Equal(2.4, report.Cpus[1].TotalMs, 4); // no more than the time that passed
        Assert.Equal(0.3, report.Cpus[2].TotalMs, 4);
        Assert.Equal(2.7, report.TotalMs, 4);
        Assert.Equal(1.0, report.UsbStackMs!.Value, 4);
        Assert.Equal(1.7, report.Suggestion!.Candidates.Single(c => c.Cpu == 1).InterferenceMs, 4);

        InterruptReport shuffled = InterruptAnalysis.Build([.. nested.Reverse()], Freq, 1, 4);
        Assert.Equal(report.Drivers.Select(d => (d.Driver, d.TotalMs)), shuffled.Drivers.Select(d => (d.Driver, d.TotalMs)));

        // Two identical spans on one processor: the time is there once, and it belongs to the one that ended first.
        InterruptReport same = InterruptAnalysis.Build(
            [At(0, 0, 1, InterruptEventKind.Isr, "usbxhci.sys"), At(0, 0, 1, InterruptEventKind.Dpc, "ndis.sys")], Freq, 1, 4);
        Assert.Equal(1.0, same.TotalMs, 4);
        Assert.Equal(1.0, same.UsbStackMs!.Value, 4);
    }

    [Fact]
    public void BusyDriverCheckFlagsHeavyNonUsbDrivers()
    {
        InterruptReport report = BuildDefault();

        Assert.Contains(report.Findings, f => f.Id == "top-driver" && f.Title.Contains("dxgkrnl.sys"));
        Assert.Contains(report.Findings, f => f.Id == "busy-driver" && f.Level == InterruptFindingLevel.Warn && f.Title.Contains("dxgkrnl.sys"));
        Assert.DoesNotContain(report.Findings, f => f.Id == "busy-driver" && f.Title.Contains("nvlddmkm.sys"));
        Assert.DoesNotContain(report.Findings, f => f.Id == "busy-driver" && f.Title.Contains("usb"));
        Assert.Contains(report.Findings, f => f.Id == "usb-stack" && f.Level == InterruptFindingLevel.Ok);
        Assert.Contains(report.Findings, f => f.Id == "slow-event" && f.Level == InterruptFindingLevel.Warn && f.Title.Contains("2.000 ms"));

        Assert.Equal(["usbhub3.sys", "usbxhci.sys"], report.UsbStackDriversSeen);
    }

    [Fact]
    public void QuietRecordingReportsNoBusyDriver()
    {
        var samples = new List<InterruptSample>
        {
            S(1, 3_000, InterruptEventKind.Dpc, "dxgkrnl.sys"), // 0.3 ms
            S(2, 1_000, InterruptEventKind.Isr, "usbxhci.sys", 0x1000, 0x41),
            S(3, 500, InterruptEventKind.Dpc, "usbhub3.sys"),
        };

        InterruptReport report = InterruptAnalysis.Build(samples, Freq, 10.0, 8);

        Assert.Contains(report.Findings, f => f.Id == "busy-driver" && f.Level == InterruptFindingLevel.Ok);
        Assert.Contains(report.Findings, f => f.Id == "slow-event" && f.Level == InterruptFindingLevel.Ok);
        Assert.DoesNotContain(report.Findings, f => f.Id == "busy-driver" && f.Level == InterruptFindingLevel.Warn);
    }

    [Fact]
    public void MissingUsbStackActivityIsCalledOut()
    {
        var samples = new List<InterruptSample>
        {
            S(4, 50_000, InterruptEventKind.Dpc, "ndis.sys"),
        };

        InterruptReport report = InterruptAnalysis.Build(samples, Freq, 10.0, 8);

        Assert.Empty(report.UsbStackDriversSeen);
        Assert.Contains(report.Findings, f => f.Id == "no-usb-stack" && f.Level == InterruptFindingLevel.Warn);
        Assert.Contains(report.Findings, f => f.Id == "busy-driver" && f.Title.Contains("ndis.sys"));
        Assert.Contains("No named USB stack driver appeared", report.Suggestion!.Rationale);
    }

    [Fact]
    public void TheSharedFrameworkIsNeverBlamed()
    {
        // Wdf01000.sys runs work for USB drivers and for others. Nothing in the trace tells which.
        InterruptReport report = InterruptAnalysis.Build(
            [S(4, 50_000, InterruptEventKind.Dpc, "Wdf01000.sys"), S(5, 1_000, InterruptEventKind.Dpc, "ndis.sys")], Freq, 10.0, 8);

        Assert.DoesNotContain(report.Findings, f => f.Id == "busy-driver" && f.Title.Contains("Wdf01000.sys"));
        Assert.Contains(report.Findings, f => f.Id == "no-usb-stack" && f.Level == InterruptFindingLevel.Info);
    }

    [Fact]
    public void LostBuffersMakeAReportPartial()
    {
        InterruptReport report = InterruptAnalysis.Build([S(1, 500, InterruptEventKind.Dpc, "usbhub3.sys")], Freq, 10.0, 8, buffersLost: 3);

        Assert.Equal(3, report.BuffersLost);
        Assert.Contains(report.Findings, f => f.Id == "events-lost" && f.Title.Contains("3 buffer"));
    }

    [Fact]
    public void UsbStackMatchingAcceptsServiceNamesWithoutExtension()
    {
        Assert.True(InterruptAnalysis.IsUsbStackDriver("usbxhci.sys"));
        Assert.True(InterruptAnalysis.IsUsbStackDriver("USBXHCI"));
        Assert.True(InterruptAnalysis.IsUsbStackDriver("usbhub3.sys"));
        Assert.False(InterruptAnalysis.IsUsbStackDriver("Wdf01000.sys"));
        Assert.False(InterruptAnalysis.IsUsbStackDriver("nvlddmkm.sys"));
        Assert.True(InterruptAnalysis.IsUsbStackDriver("myhci.sys", ["MYHCI"]));
    }

    [Fact]
    public void SuggestionAvoidsBusyCpusAndCpuZero()
    {
        InterruptReport report = BuildDefault();
        InterruptLayoutSuggestion suggestion = report.Suggestion!;

        Assert.Equal(2, suggestion.SuggestedCpus.Count);
        Assert.DoesNotContain(0, suggestion.SuggestedCpus);
        Assert.DoesNotContain(2, suggestion.SuggestedCpus);
        Assert.DoesNotContain(3, suggestion.SuggestedCpus);
        Assert.Equal([1, 4], suggestion.SuggestedCpus);
        Assert.Contains("CPU 0 is skipped", suggestion.Rationale);
        Assert.Equal("Windows default", suggestion.CurrentPlacement);
        Assert.Equal(2, suggestion.Candidates.Count(c => c.Selected));
        Assert.Equal(16, suggestion.Candidates.Count); // 15 ranked CPUs + CPU 0 listed at the end
        Assert.False(suggestion.Candidates.Single(c => c.Cpu == 0).Selected);
        Assert.All(suggestion.Candidates.Where(c => c.Cpu == 2), c => Assert.Equal(3.0, c.InterferenceMs, 3));
    }

    [Fact]
    public void SuggestionHandlesSmallMachines()
    {
        var samples = new List<InterruptSample>
        {
            S(0, 50_000, InterruptEventKind.Dpc, "dxgkrnl.sys"),
            S(1, 1_000, InterruptEventKind.Dpc, "usbxhci.sys"),
        };

        InterruptReport two = InterruptAnalysis.Build(samples, Freq, 10.0, 2);
        Assert.Equal([1], two.Suggestion!.SuggestedCpus);
        Assert.DoesNotContain("CPU 0 is skipped", two.Suggestion.Rationale);

        InterruptReport one = InterruptAnalysis.Build([S(0, 50_000, InterruptEventKind.Dpc, "dxgkrnl.sys")], Freq, 10.0, 1);
        Assert.Equal([0], one.Suggestion!.SuggestedCpus);
    }

    [Fact]
    public void EmptyWindowProducesNoEventsFinding()
    {
        InterruptReport report = InterruptAnalysis.Build([], Freq, 10.0, 8);

        Assert.Equal(0, report.TotalMs);
        Assert.Empty(report.Drivers);
        Assert.Contains(report.Findings, f => f.Id == "no-events" && f.Level == InterruptFindingLevel.Warn);
        Assert.NotNull(report.Suggestion);
        Assert.Single(report.Suggestion!.SuggestedCpus);
    }

    [Fact]
    public void SlowEventsAreSortedCappedAndClamped()
    {
        var samples = new List<InterruptSample>();
        for (int i = 0; i < 15; i++)
        {
            samples.Add(S(i % 4, (i + 1) * 1000, InterruptEventKind.Dpc, "ntoskrnl.exe", (ulong)(0x1000 + i)));
        }

        samples.Add(S(1, -500, InterruptEventKind.Dpc, ""));
        InterruptReport report = InterruptAnalysis.Build(samples, Freq, 5.0, 8);

        Assert.Equal(10, report.Slowest.Count);
        Assert.Equal(1.5, report.Slowest[0].ElapsedMs, 3);
        Assert.Equal(0.6, report.Slowest[^1].ElapsedMs, 3);
        Assert.True(report.Slowest.Zip(report.Slowest.Skip(1), (a, b) => a.ElapsedMs >= b.ElapsedMs).All(static ok => ok));
        Assert.Equal(16, report.DpcCount);
        Assert.Contains(report.Drivers, d => d.Driver == "unknown");
    }

    [Fact]
    public void AllSlowEventsAreCountedNotOnlyTheListedOnes()
    {
        var samples = Enumerable.Range(0, 25).Select(i => S(1, (int)(Freq / 500), InterruptEventKind.Dpc, "ndis.sys")).ToArray();
        InterruptReport report = InterruptAnalysis.Build(samples, Freq, 5.0, 8);
        Assert.Contains("this window had 25 such event(s)", Assert.Single(report.Findings, f => f.Id == "slow-event").Detail);
    }

    [Fact]
    public void EventsLostAndTruncationAreReported()
    {
        InterruptReport report = InterruptAnalysis.Build(
            [S(1, 1000, InterruptEventKind.Dpc, "ntoskrnl.exe")],
            Freq,
            1.0,
            4,
            eventsLost: 12,
            note: "example note",
            truncated: true);

        Assert.Contains(report.Findings, f => f.Id == "events-lost" && f.Level == InterruptFindingLevel.Warn);
        Assert.Contains(report.Findings, f => f.Id == "sample-cap" && f.Level == InterruptFindingLevel.Warn);
        Assert.Contains(report.Findings, f => f.Id == "note" && f.Detail == "example note");
    }

    [Fact]
    public void InvalidQpcFrequencyIsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => InterruptAnalysis.Build([], 0, 10.0, 4));
    }

    [Fact]
    public void ReportJsonRoundTrips()
    {
        InterruptReport report = BuildDefault();
        string json = InterruptReportJson.Serialize(report);
        InterruptReport back = InterruptReportJson.Deserialize(json);

        Assert.Equal(report.CollectedUtc, back.CollectedUtc);
        Assert.Equal(report.TotalMs, back.TotalMs);
        Assert.Equal(report.DpcCount, back.DpcCount);
        Assert.Equal(report.Drivers.Count, back.Drivers.Count);
        Assert.Equal(report.Drivers[0].Driver, back.Drivers[0].Driver);
        Assert.Equal(report.UsbStackDriversSeen, back.UsbStackDriversSeen);
        Assert.NotNull(back.Suggestion);
        Assert.Equal(report.Suggestion!.SuggestedCpus, back.Suggestion!.SuggestedCpus);
        Assert.Equal(report.Suggestion.Rationale, back.Suggestion.Rationale);
        Assert.Contains(back.Findings, f => f.Id == "busy-driver" && f.Level == InterruptFindingLevel.Warn);
    }
}
