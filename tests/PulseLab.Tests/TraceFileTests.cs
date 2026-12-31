using PulseLab.Core;

namespace PulseLab.Tests;

public class TraceFileTests
{
    private const long Freq = SyntheticTrace.DefaultQpcFrequency;

    [Fact]
    public void RoundTrip_Compressed_PreservesEverything()
    {
        IReadOnlyList<InputEvent> events = SyntheticTrace.GenerateMouse(1000, 1, SyntheticProfile.Bursty, seed: 7);
        TraceMetadata metadata = MakeMetadata();

        using var stream = new MemoryStream();
        TraceFile.Write(stream, metadata, Freq, events, captureDurationTicks: 9_876_543, queueErrors: 2, damagedReports: 3, overflowCount: 4, compress: true);
        stream.Position = 0;

        TraceData data = TraceFile.Read(stream);

        Assert.True(data.Compressed);
        Assert.Equal(Freq, data.QpcFrequency);
        Assert.Equal(9_876_543, data.CaptureDurationTicks);
        Assert.Equal(2, data.QueueErrors);
        Assert.Equal(3, data.DamagedReports);
        Assert.Equal(4, data.OverflowCount);
        Assert.Equal(TraceEventKind.Mouse, data.EventKind);
        Assert.Equal(metadata.DeviceName, data.Metadata.DeviceName);
        Assert.Equal(metadata.DeviceId, data.Metadata.DeviceId);
        Assert.Equal(metadata.TargetRateHz, data.Metadata.TargetRateHz);
        Assert.Equal(metadata.Label, data.Metadata.Label);
        Assert.Equal(metadata.AppVersion, data.Metadata.AppVersion);
        Assert.Equal(metadata.CreatedUtc, data.Metadata.CreatedUtc);
        Assert.Equal(events.Count, data.Events.Count);
        for (int i = 0; i < events.Count; i++)
        {
            Assert.Equal(events[i], data.Events[i]);
        }
    }

    [Fact]
    public void RoundTrip_Uncompressed_PreservesEverything()
    {
        IReadOnlyList<InputEvent> events = SyntheticTrace.GenerateMouse(1000, 1, SyntheticProfile.Steady);
        TraceMetadata metadata = MakeMetadata();

        using var stream = new MemoryStream();
        TraceFile.Write(stream, metadata, Freq, events, compress: false);
        stream.Position = 0;

        TraceData data = TraceFile.Read(stream);

        Assert.False(data.Compressed);
        Assert.Equal(events.Count, data.Events.Count);
        Assert.Equal(events[0], data.Events[0]);
        Assert.Equal(events[^1], data.Events[^1]);
    }

    [Fact]
    public void FileRoundTrip_AnalyzeMatchesInMemory()
    {
        IReadOnlyList<InputEvent> events = SyntheticTrace.GenerateMouse(8000, 1, SyntheticProfile.Jittery, seed: 99);
        TraceMetadata metadata = MakeMetadata();
        string path = Path.Combine(Path.GetTempPath(), $"pulselab-test-{Guid.NewGuid():N}.plab");
        try
        {
            TraceFile.WriteToFile(path, metadata, Freq, events, captureDurationTicks: 10_000_000);
            TraceData data = TraceFile.ReadFromFile(path);
            DeliveryStats fromFile = data.Analyze();
            DeliveryStats inMemory = DeliveryAnalysis.Run(events, Freq, 10_000_000);

            Assert.Equal(inMemory.PeriodRateHz, fromFile.PeriodRateHz, 9);
            Assert.Equal(inMemory.PeriodMs, fromFile.PeriodMs, 9);
            Assert.Equal(inMemory.IntervalCount, fromFile.IntervalCount);
            Assert.Equal(inMemory.P99Ms, fromFile.P99Ms, 9);
            Assert.Equal(inMemory.LongestMs, fromFile.LongestMs, 9);
            Assert.Equal(inMemory.TimingTrusted, fromFile.TimingTrusted);
            Assert.True(fromFile.TimingTrusted);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Read_RejectsBadMagic()
    {
        using var stream = new MemoryStream(new byte[128]);
        Assert.Throws<InvalidDataException>(() => TraceFile.Read(stream));
    }

    [Fact]
    public void Read_RejectsUnsupportedVersion()
    {
        using var stream = BuildValidStream();
        stream.GetBuffer()[4] = 99;
        stream.Position = 0;
        Assert.Throws<InvalidDataException>(() => TraceFile.Read(stream));
    }

    [Fact]
    public void Read_RejectsTruncatedHeader()
    {
        using var stream = new MemoryStream([0x50, 0x4C, 0x41]);
        Assert.Throws<EndOfStreamException>(() => TraceFile.Read(stream));
    }

    [Fact]
    public void Read_RejectsTruncatedPayload()
    {
        using var full = BuildValidStream();
        byte[] bytes = full.ToArray();
        using var truncated = new MemoryStream(bytes[..(bytes.Length - 15)]);
        Assert.Throws<InvalidDataException>(() => TraceFile.Read(truncated));
    }

    /// <summary>The offsets are those of the duration, the read errors, the damaged reports and the lost ones.</summary>
    [Theory]
    [InlineData(28, 8)]
    [InlineData(36, 4)]
    [InlineData(40, 4)]
    [InlineData(44, 4)]
    public void Read_RejectsNegativeDurationAndCounts(int offset, int length)
    {
        using var stream = BuildValidStream();
        stream.GetBuffer().AsSpan(offset, length).Fill(0xFF);
        Assert.Throws<InvalidDataException>(() => TraceFile.Read(stream));
    }

    private static MemoryStream BuildValidStream()
    {
        IReadOnlyList<InputEvent> events = SyntheticTrace.GenerateMouse(1000, 1, SyntheticProfile.Steady);
        var stream = new MemoryStream();
        TraceFile.Write(stream, MakeMetadata(), Freq, events, compress: false);
        stream.Position = 0;
        return stream;
    }

    private static TraceMetadata MakeMetadata() =>
        new()
        {
            DeviceName = "Test Mouse",
            DeviceId = 3,
            TargetRateHz = 1000,
            Label = "unit-test",
            AppVersion = "0.1.0",
            CreatedUtc = new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero),
        };
}
