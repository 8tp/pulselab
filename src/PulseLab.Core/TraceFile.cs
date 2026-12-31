using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PulseLab.Core;

/// <summary>Descriptive fields stored alongside a raw trace. Never contains a user or machine name.</summary>
public sealed record TraceMetadata
{
    public string? DeviceName { get; init; }
    /// <summary>Digest of the USB parent instance (serial or port) and interface. Never a raw serial.</summary>
    public string? DeviceIdentity { get; init; }
    public string? UsbRevision { get; init; }
    public string? UsbBcdDevice { get; init; }
    public string? HidVersion { get; init; }
    public string? HidProduct { get; init; }
    /// <summary>What the mouse was connected through, from the CPU outwards: "CPU", "Chipset", the controller, then each hub.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? UsbRoute { get; init; }
    public int DeviceId { get; init; }
    public double? TargetRateHz { get; init; }
    /// <summary>How often the USB port of the mouse is asked for reports, at most.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? PortRateHz { get; init; }
    public string? Label { get; init; }
    public string? AppVersion { get; init; }
    public DateTimeOffset CreatedUtc { get; init; }

    /// <summary>What the PC was doing: Idle, Desktop, Gaming or a name of your own. Only runs with the same load are compared.</summary>
    public string? Load { get; init; }

    /// <summary>Score formula that was current when the run was saved. Scores are worked out again on load.</summary>
    public string? ScoreVersion { get; init; }

    /// <summary>The test this run belongs to, if it is one of a series before and after a change.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestMark? Test { get; init; }

    /// <summary>How busy the PC was. It does not enter the score.</summary>
    public PcActivity? Activity { get; init; }
}

/// <summary>The CPU time one program used while a run was recorded.</summary>
public sealed record ProcessCpuInfo(string Name, double CpuMs);

/// <summary>
/// How busy the PC was while a run was recorded: the CPU as a whole, its share of DPC, interrupt and kernel time,
/// PulseLab's own CPU time and the busiest other programs. Traces with only the first three fields can still be read.
/// </summary>
public sealed record PcActivity
{
    public double CpuBusyPercent { get; init; }
    public double ProcessCpuMs { get; init; }
    public double DurationSeconds { get; init; }
    public double? DpcPercent { get; init; }
    public double? InterruptPercent { get; init; }
    public double? PrivilegedPercent { get; init; }
    public IReadOnlyList<ProcessCpuInfo>? TopProcesses { get; init; }

    public PcActivity()
    {
    }

    public PcActivity(double cpuBusyPercent, double processCpuMs, double durationSeconds)
    {
        CpuBusyPercent = cpuBusyPercent;
        ProcessCpuMs = processCpuMs;
        DurationSeconds = durationSeconds;
    }

    public PcActivity(
        double cpuBusyPercent,
        double processCpuMs,
        double durationSeconds,
        double? dpcPercent,
        double? interruptPercent,
        double? privilegedPercent = null,
        IReadOnlyList<ProcessCpuInfo>? topProcesses = null)
        : this(cpuBusyPercent, processCpuMs, durationSeconds)
    {
        DpcPercent = dpcPercent;
        InterruptPercent = interruptPercent;
        PrivilegedPercent = privilegedPercent;
        TopProcesses = topProcesses;
    }
}

[JsonSerializable(typeof(TraceMetadata))]
internal partial class TraceJsonContext : JsonSerializerContext
{
}

/// <summary>A decoded trace file: metadata, clock, capture integrity counters and raw events.</summary>
public sealed record TraceData
{
    public required TraceMetadata Metadata { get; init; }
    public required long QpcFrequency { get; init; }
    public required IReadOnlyList<InputEvent> Events { get; init; }
    public TraceEventKind EventKind { get; init; } = TraceEventKind.Mouse;
    public long CaptureDurationTicks { get; init; }
    public int QueueErrors { get; init; }
    public int DamagedReports { get; init; }
    public int OverflowCount { get; init; }
    public bool Compressed { get; init; }

    public DeliveryStats Analyze() =>
        DeliveryAnalysis.Run(Events, QpcFrequency, CaptureDurationTicks, QueueErrors, DamagedReports, Metadata.PortRateHz);
}

/// <summary>
/// Trace file (<c>.plab</c>): fixed binary header, UTF-8 JSON metadata, then fixed-size
/// little-endian records, optionally Brotli-compressed. Versioned so old files stay readable.
/// v1 records are 30 bytes; v2 records are 40 bytes and add wheel delta and raw buttons.
/// </summary>
public static class TraceFile
{
    public const uint Magic = 0x42414C50; // "PLAB" little-endian
    public const byte CurrentVersion = 2;
    public const int RecordSizeV1 = 30;
    public const int RecordSizeV2 = 40;
    private const int FixedHeaderSize = 4 + 4 + 8 + 8 + 4 + 8 + 12 + 4;
    private const byte FlagCompressed = 0x01;

    public static void WriteToFile(
        string path,
        TraceMetadata metadata,
        long qpcFrequency,
        IReadOnlyList<InputEvent> events,
        long captureDurationTicks = 0,
        int queueErrors = 0,
        int damagedReports = 0,
        int overflowCount = 0,
        bool compress = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using FileStream stream = File.Create(path);
        Write(stream, metadata, qpcFrequency, events, captureDurationTicks, queueErrors, damagedReports, overflowCount, compress);
    }

    public static TraceData ReadFromFile(string path, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using FileStream stream = File.OpenRead(path);
        return Read(stream, token);
    }

    public static void Write(
        Stream stream,
        TraceMetadata metadata,
        long qpcFrequency,
        IReadOnlyList<InputEvent> events,
        long captureDurationTicks = 0,
        int queueErrors = 0,
        int damagedReports = 0,
        int overflowCount = 0,
        bool compress = true)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(qpcFrequency);
        ArgumentOutOfRangeException.ThrowIfNegative(captureDurationTicks);

        byte[] metadataBytes = JsonSerializer.SerializeToUtf8Bytes(metadata, TraceJsonContext.Default.TraceMetadata);

        Span<byte> header = stackalloc byte[FixedHeaderSize];
        BinaryPrimitives.WriteUInt32LittleEndian(header[0..4], Magic);
        header[4] = CurrentVersion;
        header[5] = compress ? FlagCompressed : (byte)0;
        header[6] = (byte)TraceEventKind.Mouse;
        header[7] = 0;
        BinaryPrimitives.WriteInt64LittleEndian(header[8..16], qpcFrequency);
        BinaryPrimitives.WriteInt64LittleEndian(header[16..24], metadata.CreatedUtc.UtcTicks);
        BinaryPrimitives.WriteInt32LittleEndian(header[24..28], events.Count);
        BinaryPrimitives.WriteInt64LittleEndian(header[28..36], captureDurationTicks);
        BinaryPrimitives.WriteInt32LittleEndian(header[36..40], queueErrors);
        BinaryPrimitives.WriteInt32LittleEndian(header[40..44], damagedReports);
        BinaryPrimitives.WriteInt32LittleEndian(header[44..48], overflowCount);
        BinaryPrimitives.WriteInt32LittleEndian(header[48..52], metadataBytes.Length);
        stream.Write(header);
        stream.Write(metadataBytes);

        Stream payload = compress
            ? new BrotliStream(stream, CompressionLevel.Optimal, leaveOpen: true)
            : stream;
        try
        {
            Span<byte> record = stackalloc byte[RecordSizeV2];
            foreach (InputEvent e in events)
            {
                record.Clear();
                EncodeV2(e, record);
                payload.Write(record);
            }
        }
        finally
        {
            if (compress)
            {
                payload.Dispose();
            }
        }
    }

    public static TraceData Read(Stream stream, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        Span<byte> header = stackalloc byte[FixedHeaderSize];
        stream.ReadExactly(header);

        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(header[0..4]);
        if (magic != Magic)
        {
            throw new InvalidDataException("Not a PulseLab trace file (bad magic).");
        }

        byte version = header[4];
        if (version is not (1 or CurrentVersion))
        {
            throw new InvalidDataException($"Unsupported PulseLab trace version {version}; this build reads versions 1 and {CurrentVersion}.");
        }

        byte flags = header[5];
        byte eventKind = header[6];
        if (eventKind != (byte)TraceEventKind.Mouse)
        {
            throw new InvalidDataException($"Unsupported trace event kind {eventKind}.");
        }

        long qpcFrequency = BinaryPrimitives.ReadInt64LittleEndian(header[8..16]);
        long createdUtcTicks = BinaryPrimitives.ReadInt64LittleEndian(header[16..24]);
        int eventCount = BinaryPrimitives.ReadInt32LittleEndian(header[24..28]);
        long captureDurationTicks = BinaryPrimitives.ReadInt64LittleEndian(header[28..36]);
        int queueErrors = BinaryPrimitives.ReadInt32LittleEndian(header[36..40]);
        int damagedReports = BinaryPrimitives.ReadInt32LittleEndian(header[40..44]);
        int overflowCount = BinaryPrimitives.ReadInt32LittleEndian(header[44..48]);
        int metadataLength = BinaryPrimitives.ReadInt32LittleEndian(header[48..52]);

        if (qpcFrequency <= 0)
        {
            throw new InvalidDataException("Trace header has an invalid QPC frequency.");
        }

        if (captureDurationTicks < 0 || queueErrors < 0 || damagedReports < 0 || overflowCount < 0)
        {
            throw new InvalidDataException("Trace header has a negative duration or count.");
        }

        if (eventCount is < 0 or > 10_000_000 || metadataLength < 0 || metadataLength > 1_048_576)
        {
            throw new InvalidDataException("Trace header has invalid lengths.");
        }

        if (createdUtcTicks < 0 || createdUtcTicks > DateTime.MaxValue.Ticks)
        {
            throw new InvalidDataException("Trace creation time is out of range.");
        }

        byte[] metadataBytes = new byte[metadataLength];
        stream.ReadExactly(metadataBytes);
        TraceMetadata metadata;
        try
        {
            metadata = JsonSerializer.Deserialize(metadataBytes, TraceJsonContext.Default.TraceMetadata)
                ?? throw new InvalidDataException("Trace metadata is empty.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Trace metadata is invalid.", ex);
        }

        bool compressed = (flags & FlagCompressed) != 0;
        Stream payload = compressed
            ? new BrotliStream(stream, CompressionMode.Decompress, leaveOpen: true)
            : stream;
        int recordSize = version == 1 ? RecordSizeV1 : RecordSizeV2;
        // A truncated file can declare billions of records. Grow only as records arrive.
        var events = new List<InputEvent>(Math.Min(eventCount, 100_000));
        try
        {
            byte[] record = new byte[recordSize];
            for (int i = 0; i < eventCount; i++)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                payload.ReadExactly(record);
                events.Add(version == 1 ? DecodeV1(record) : DecodeV2(record));
            }
        }
        catch (EndOfStreamException ex)
        {
            throw new InvalidDataException("Trace payload ended before all events were read.", ex);
        }
        catch (InvalidOperationException ex) // what the decompressor throws for damaged data
        {
            throw new InvalidDataException("Trace payload is damaged.", ex);
        }
        finally
        {
            if (compressed)
            {
                payload.Dispose();
            }
        }

        return new TraceData
        {
            Metadata = metadata with { CreatedUtc = new DateTimeOffset(createdUtcTicks, TimeSpan.Zero) },
            QpcFrequency = qpcFrequency,
            Events = events,
            EventKind = TraceEventKind.Mouse,
            CaptureDurationTicks = captureDurationTicks,
            QueueErrors = queueErrors,
            DamagedReports = damagedReports,
            OverflowCount = overflowCount,
            Compressed = compressed,
        };
    }

    private static void EncodeV2(in InputEvent e, Span<byte> record)
    {
        BinaryPrimitives.WriteInt64LittleEndian(record[0..8], e.Ticks);
        BinaryPrimitives.WriteInt32LittleEndian(record[8..12], e.DeviceId);
        BinaryPrimitives.WriteInt32LittleEndian(record[12..16], e.Dx);
        BinaryPrimitives.WriteInt32LittleEndian(record[16..20], e.Dy);
        BinaryPrimitives.WriteUInt16LittleEndian(record[20..22], e.Buttons);
        record[22] = (byte)e.Stamp;
        record[23] = (byte)e.Source;
        BinaryPrimitives.WriteInt32LittleEndian(record[24..28], e.Batch);
        record[28] = e.BatchPlace;
        record[29] = e.BatchLength;
        BinaryPrimitives.WriteInt16LittleEndian(record[30..32], e.WheelDelta);
        BinaryPrimitives.WriteUInt32LittleEndian(record[32..36], e.RawButtons);
    }

    private static InputEvent DecodeV2(ReadOnlySpan<byte> record) =>
        new(
            BinaryPrimitives.ReadInt64LittleEndian(record[0..8]),
            BinaryPrimitives.ReadInt32LittleEndian(record[8..12]),
            BinaryPrimitives.ReadInt32LittleEndian(record[12..16]),
            BinaryPrimitives.ReadInt32LittleEndian(record[16..20]),
            BinaryPrimitives.ReadUInt16LittleEndian(record[20..22]),
            (StampKind)record[22],
            (InputSource)record[23],
            BinaryPrimitives.ReadInt32LittleEndian(record[24..28]),
            record[28],
            record[29],
            BinaryPrimitives.ReadInt16LittleEndian(record[30..32]),
            BinaryPrimitives.ReadUInt32LittleEndian(record[32..36]));

    private static InputEvent DecodeV1(ReadOnlySpan<byte> record) =>
        new(
            BinaryPrimitives.ReadInt64LittleEndian(record[0..8]),
            BinaryPrimitives.ReadInt32LittleEndian(record[8..12]),
            BinaryPrimitives.ReadInt32LittleEndian(record[12..16]),
            BinaryPrimitives.ReadInt32LittleEndian(record[16..20]),
            BinaryPrimitives.ReadUInt16LittleEndian(record[20..22]),
            (StampKind)record[22],
            (InputSource)record[23],
            BinaryPrimitives.ReadInt32LittleEndian(record[24..28]),
            record[28],
            record[29]);
}
