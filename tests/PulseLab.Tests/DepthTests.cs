using PulseLab.Core;

namespace PulseLab.Tests;

public class DepthTests
{
    private static TraceData BuildTrace(PcActivity? during = null)
    {
        IReadOnlyList<InputEvent> events = SyntheticTrace.GenerateMouse(1000, 2.0, SyntheticProfile.Steady, seed: 7);
        return new TraceData
        {
            Metadata = new TraceMetadata
            {
                DeviceName = "SuperMouse 8000  ·  VID_1234 PID_5678",
                DeviceId = 3,
                TargetRateHz = 1000,
                Label = "live-10s",
                AppVersion = "0.3.0",
                CreatedUtc = new DateTimeOffset(2026, 12, 29, 20, 7, 43, TimeSpan.Zero),
                Load = RunStore.DefaultLoad,
                ScoreVersion = Scoring.TimingVersion,
                Activity = during,
            },
            QpcFrequency = SyntheticTrace.DefaultQpcFrequency,
            Events = events,
            CaptureDurationTicks = events[^1].Ticks - events[0].Ticks,
        };
    }

    [Fact]
    public void ActivitySupportsExtendedContextAndOldThreeFieldJson()
    {
        PcActivity extended = new(4.2, 38.0, 10.0, 0.18, 0.06, 1.9, [new ProcessCpuInfo("explorer", 210.0), new ProcessCpuInfo("dwm", 180.0)]);
        Assert.Equal(0.18, extended.DpcPercent);
        Assert.Equal(0.06, extended.InterruptPercent);
        Assert.Equal(2, extended.TopProcesses!.Count);

        PcActivity few = new(3.0, 12.0, 5.0);
        Assert.Null(few.DpcPercent);
        Assert.Null(few.TopProcesses);
        Assert.Equal(12.0, few.ProcessCpuMs);

        byte[] bytes;
        using (var ms = new MemoryStream())
        {
            TraceFile.Write(ms, new TraceMetadata { DeviceName = "m", Activity = extended, CreatedUtc = DateTimeOffset.UtcNow }, 10_000_000, []);
            bytes = ms.ToArray();
        }

        TraceData read = TraceFile.Read(new MemoryStream(bytes));
        Assert.NotNull(read.Metadata.Activity);
        Assert.Equal(0.18, read.Metadata.Activity!.DpcPercent);
        Assert.Equal("explorer", read.Metadata.Activity.TopProcesses![0].Name);

        MemoryStream stream = new();
        TraceFile.Write(stream, new TraceMetadata { DeviceName = "m", Activity = few, CreatedUtc = DateTimeOffset.UtcNow }, 10_000_000, []);
        stream.Position = 0;
        TraceData fewRead = TraceFile.Read(stream);
        Assert.Null(fewRead.Metadata.Activity!.DpcPercent);
        Assert.Equal(3.0, fewRead.Metadata.Activity.CpuBusyPercent);
    }

    [Fact]
    public void AnonymizerRemovesIdentityAndKeepsMetrics()
    {
        PcActivity during = new(4.2, 38.0, 10.0, 0.18, 0.06, 1.9, [new ProcessCpuInfo("chrome", 95.0)]);
        TraceData original = BuildTrace(during);
        TraceData anonymous = TraceAnonymizer.Anonymize(original);

        Assert.Equal(TraceAnonymizer.AnonymousDeviceName, anonymous.Metadata.DeviceName);
        Assert.Equal(0, anonymous.Metadata.DeviceId);
        Assert.Equal("anonymised", anonymous.Metadata.Label);
        Assert.Null(anonymous.Metadata.Activity!.TopProcesses);
        Assert.Equal(0, anonymous.Metadata.CreatedUtc.Minute % 5);
        Assert.Equal(0, anonymous.Metadata.CreatedUtc.Second);
        Assert.Equal(20, anonymous.Metadata.CreatedUtc.Hour);
        Assert.Equal(5, anonymous.Metadata.CreatedUtc.Minute);
        Assert.Equal(0, anonymous.Events[0].Ticks);
        Assert.All(anonymous.Events, e => Assert.Equal(0, e.DeviceId));
        Assert.Equal(original.Events.Count, anonymous.Events.Count);

        DeliveryStats before = original.Analyze();
        DeliveryStats after = anonymous.Analyze();
        Assert.Equal(before.PeriodRateHz, after.PeriodRateHz);
        Assert.Equal(before.MedianMs, after.MedianMs);
        Assert.Equal(before.P99Ms, after.P99Ms);
        Assert.Equal(before.IntervalCount, after.IntervalCount);
        Assert.Equal(before.LateCount, after.LateCount);

        using var ms = new MemoryStream();
        TraceFile.Write(ms, anonymous.Metadata, anonymous.QpcFrequency, anonymous.Events, anonymous.CaptureDurationTicks);
        ms.Position = 0;
        TraceData roundTrip = TraceFile.Read(ms);
        Assert.Equal(TraceAnonymizer.AnonymousDeviceName, roundTrip.Metadata.DeviceName);
        Assert.Equal(after.MedianMs, roundTrip.Analyze().MedianMs);
    }

    [Fact]
    public void AnonymizerPreservesSeparateStreamsAndPrimaryTieBreak()
    {
        TraceData data = BuildTrace();
        data = data with
        {
            Metadata = data.Metadata with { DeviceId = 17, Load = "private project", Label = "showcase" },
            Events = data.Events.Take(100).SelectMany(e => new[]
            {
                e with { DeviceId = 91, Dx = 7 },
                e with { DeviceId = 17, Ticks = e.Ticks + 10, Dx = 3 },
            }).ToArray(),
        };

        TraceData copy = TraceAnonymizer.Anonymize(data);
        Assert.True(RunStore.IsSynthetic(copy.Metadata));
        Assert.Equal("anonymised", copy.Metadata.Load);
        Assert.Equal(0, copy.Metadata.DeviceId);
        Assert.Equal(1, copy.Events[0].DeviceId);
        Assert.Equal(0, copy.Events[1].DeviceId);
        DeliveryStats before = data.Analyze();
        DeliveryStats after = copy.Analyze();
        Assert.Equal(before.IntervalsMs, after.IntervalsMs);
        Assert.Equal(before.PointerCounts, after.PointerCounts);
        Assert.Equal(before.ReportsPerDevice, after.ReportsPerDevice);
        Assert.True(RunIssues.Find(after).HasFlag(RunIssue.SecondMouse));
    }

    [Fact]
    public void InvalidTraceMetadataAndShortPayloadAreDataErrors()
    {
        using var stream = new MemoryStream();
        TraceFile.Write(stream, BuildTrace().Metadata, 10_000_000, [], compress: false);
        byte[] bytes = stream.ToArray();
        bytes[52] = 0;
        Assert.Throws<InvalidDataException>(() => TraceFile.Read(new MemoryStream(bytes)));
        bytes = stream.ToArray();
        BitConverter.GetBytes(long.MaxValue).CopyTo(bytes, 16);
        Assert.Throws<InvalidDataException>(() => TraceFile.Read(new MemoryStream(bytes)));
        bytes = stream.ToArray();
        BitConverter.GetBytes(int.MaxValue).CopyTo(bytes, 24);
        Assert.Throws<InvalidDataException>(() => TraceFile.Read(new MemoryStream(bytes)));
    }

    [Fact]
    public void AnonymizerHidesThePlaceInTheSession()
    {
        TraceData data = BuildTrace();
        data = data with { Events = data.Events.Select(e => e with { Batch = e.Batch + 5000 }).ToArray() };
        int first = data.Events[0].Batch;

        TraceData copy = TraceAnonymizer.Anonymize(data);

        Assert.Equal(data.Events.Select(e => e.Batch - first), copy.Events.Select(e => e.Batch));
    }

    [Fact]
    public void OneDamagedTraceDoesNotHideTheOthers()
    {
        string dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            TraceData data = BuildTrace();
            string good = Path.Combine(dir, "good.plab"), bad = Path.Combine(dir, "bad.plab");
            using (var stream = File.Create(good)) TraceFile.Write(stream, data.Metadata, data.QpcFrequency, data.Events, data.CaptureDurationTicks);
            byte[] bytes = File.ReadAllBytes(good);
            int damaged = 0;
            for (int at = bytes.Length / 2; at < bytes.Length - 8; at += 97)
            {
                byte[] copy = [.. bytes];
                for (int i = 0; i < 8; i++) copy[at + i] ^= 0xFF;
                // Either the file still reads or it is reported as bad data. Nothing else may escape.
                try { _ = TraceFile.Read(new MemoryStream(copy)); }
                catch (InvalidDataException) { damaged++; File.WriteAllBytes(bad, copy); }
            }

            Assert.True(damaged > 0);
            Assert.Equal(good, Assert.Single(new RunSummaryCache().Load(dir)).Path);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void AnonymizerHandlesEmptyTrace()
    {
        TraceData empty = new()
        {
            Metadata = new TraceMetadata { DeviceName = "Mouse", CreatedUtc = new DateTimeOffset(2026, 1, 1, 23, 58, 10, TimeSpan.Zero) },
            QpcFrequency = 10_000_000,
            Events = [],
        };

        TraceData anonymous = TraceAnonymizer.Anonymize(empty);
        Assert.Empty(anonymous.Events);
        Assert.Equal(55, anonymous.Metadata.CreatedUtc.Minute);
        Assert.Null(anonymous.Metadata.Activity);
    }
}
