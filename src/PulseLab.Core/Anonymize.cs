namespace PulseLab.Core;

/// <summary>
/// Produces a shareable copy of a trace: device identity is replaced, event device ids are renumbered,
/// timestamps and batch numbers start from zero (no machine uptime, QPC phase or place in a session), the creation time is
/// rounded to five minutes and per-process context is removed. Distinct device streams and their tie-break order are preserved.
/// </summary>
public static class TraceAnonymizer
{
    public const string AnonymousDeviceName = "Anonymous mouse";

    public static TraceMetadata AnonymizeMetadata(TraceMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        DateTime utc = metadata.CreatedUtc.UtcDateTime;
        var rounded = new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour, utc.Minute - (utc.Minute % 5), 0, TimeSpan.Zero);
        string label = RunStore.IsSynthetic(metadata) ? "synthetic" : "anonymised";

        return metadata with
        {
            DeviceName = AnonymousDeviceName,
            DeviceIdentity = null,
            UsbRevision = null,
            UsbBcdDevice = null,
            HidVersion = null,
            HidProduct = null,
            UsbRoute = null,
            Test = null,
            DeviceId = 0,
            Label = label,
            // On the command line the load is free text.
            Load = RunStore.Loads.FirstOrDefault(r => r.Equals(RunStore.LoadOf(metadata), StringComparison.OrdinalIgnoreCase))
                ?? "anonymised",
            CreatedUtc = rounded,
            Activity = metadata.Activity is null ? null : metadata.Activity with { TopProcesses = null },
        };
    }

    public static TraceData Anonymize(TraceData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        long origin = data.Events.Count == 0 ? 0 : data.Events.Min(static e => e.Ticks);
        int batch = data.Events.Count == 0 ? 0 : data.Events.Min(static e => e.Batch);

        // Metrics groups by source and device id, breaking ties on the lowest id.
        // Zeroing every device would merge unrelated mice into a new, artificial stream.
        var ids = data.Events.Select(static e => e.DeviceId).Distinct().Order()
            .Select(static (id, index) => (id, index)).ToDictionary(static p => p.id, static p => p.index);
        var events = new List<InputEvent>(data.Events.Count);
        foreach (InputEvent e in data.Events)
        {
            events.Add(e with { Ticks = e.Ticks - origin, DeviceId = ids[e.DeviceId], Batch = e.Batch - batch });
        }

        return data with
        {
            Metadata = AnonymizeMetadata(data.Metadata) with { DeviceId = ids.GetValueOrDefault(data.Metadata.DeviceId) },
            Events = events,
        };
    }
}
