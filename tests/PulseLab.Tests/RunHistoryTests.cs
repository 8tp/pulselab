using PulseLab.Core;

namespace PulseLab.Tests;

public class RunHistoryTests
{
    private static TraceData Data => new()
    {
        Metadata = new() { DeviceName = "Mouse #1  VID_1234 PID_2222 (MI_00)", DeviceIdentity = "A", UsbRevision = "0201" },
        Events = SyntheticTrace.GenerateMouse(1000, 1),
        QpcFrequency = SyntheticTrace.DefaultQpcFrequency,
    };

    [Fact]
    public void MatchesPreserveOldNamesButDistinguishIdentityRevisionAndAnonymity()
    {
        var data = Data;
        var current = RunStore.Summarize("current", data);
        var old = data.Metadata with { DeviceIdentity = null, UsbRevision = null, DeviceName = "Mouse #8 VID_1234  PID_2222 (MI_00)" };
        var anonymous = TraceAnonymizer.AnonymizeMetadata(data.Metadata);
        Assert.Null(anonymous.DeviceIdentity);
        Assert.Null(anonymous.UsbRevision);
        var matching = RunStore.Matching(current, [
            current with { Path = "unknown", Metadata = old },
            current with { Path = "new", Metadata = old with { DeviceIdentity = "A" } },
            current with { Path = "other", Metadata = old with { DeviceIdentity = "B" } },
            current with { Path = "firmware", Metadata = data.Metadata with { UsbRevision = "0202" } },
            current with { Path = "private", Metadata = anonymous },
            current with { Path = "invalid", Flags = RunIssue.ReportsLost },
        ]);
        Assert.Equal(3, matching.Comparable.Count);
        Assert.Contains(matching.Excluded, x => x.Path == "other" && x.Reason == "different device");
        Assert.Contains(matching.Excluded, x => x.Reason.Contains("0202"));
        Assert.Contains(matching.Excluded, x => x.Reason.Contains("anonymous"));
        Assert.Contains(matching.Excluded, x => x.Reason.Contains("limited"));
        Assert.Empty(RunStore.Matching(current with { Metadata = anonymous }, [current]).Comparable);
    }

    [Fact]
    public void DescriptorRevisionsRoundTripSplitRunsAndRedactTogether()
    {
        var data = Data with { Metadata = Data.Metadata with { UsbBcdDevice = "0104", HidVersion = "0203", HidProduct = "Receiver A" } };
        using var stream = new MemoryStream();
        TraceFile.Write(stream, data.Metadata, data.QpcFrequency, data.Events);
        stream.Position = 0;
        var recorded = TraceFile.Read(stream);
        Assert.Equal(data.Metadata, recorded.Metadata);
        var current = RunStore.Summarize("one", recorded);
        var hid = current with { Path = "hid", Metadata = data.Metadata with { HidVersion = "0204" } };
        var usb = current with { Path = "usb", Metadata = data.Metadata with { UsbBcdDevice = "0103" } };
        var unknown = RunStore.Summarize("unknown", Data);
        var matches = RunStore.Matching(current, [hid, usb, unknown]);
        Assert.Equal(2, matches.Comparable.Count);
        Assert.Contains(matches.Excluded, x => x.Reason.Contains("0204 → 0203"));
        Assert.Contains(matches.Excluded, x => x.Reason.Contains("0103 → 0104"));
        Assert.Single(RunStore.Matching(unknown, [hid, current]).Comparable);
        var clean = TraceAnonymizer.Anonymize(recorded).Metadata;
        Assert.Null(clean.UsbBcdDevice);
        Assert.Null(clean.HidVersion);
        Assert.Null(clean.HidProduct);
    }

    [Fact]
    public void ConnectionIsSavedAndLeftOutOfAnonymousTraces()
    {
        string[] way = ["CPU", ResultText.Chipset, "USB 3.20", "Hub <1>"];
        using var stream = new MemoryStream();
        TraceFile.Write(stream, Data.Metadata with { UsbRoute = way }, Data.QpcFrequency, Data.Events);
        stream.Position = 0;
        var recorded = TraceFile.Read(stream);
        Assert.Equal(way, recorded.Metadata.UsbRoute);
        Assert.Equal("CPU › Chipset › USB 3.20 › Hub <1>", ResultText.Route(recorded.Metadata));
        Assert.Null(TraceAnonymizer.Anonymize(recorded).Metadata.UsbRoute);

        var run = RunStore.Summarize("one", recorded);
        Assert.Contains("**Connected through:** CPU › Chipset › USB 3.20 › Hub &lt;1&gt;", RunReport.BuildMarkdown(recorded, run.Metrics, run.Score, run.Flags));
        Assert.Null(ResultText.Route(Data.Metadata));
        // Another port is a thing to compare, so it must not split the list.
        var moved = run with { Path = "two", Metadata = run.Metadata with { UsbRoute = ["CPU", "USB 3.10"] } };
        Assert.Equal(2, RunStore.Matching(run, [moved]).Comparable.Count);
    }

    [Theory]
    [InlineData("B", "0201")]
    [InlineData("A", "0202")]
    public void RunWithoutIdentityCannotPoolConflictingKnownIdsOrRevisions(string id, string revision)
    {
        var known = RunStore.Summarize("one", Data);
        var other = known with { Path = "two", Metadata = known.Metadata with { DeviceIdentity = id, UsbRevision = revision } };
        var unknown = known with { Path = "old", Metadata = known.Metadata with { DeviceIdentity = null, UsbRevision = null } };
        var result = RunStore.Matching(unknown, [known, other]);
        Assert.Equal(unknown, Assert.Single(result.Comparable));
        Assert.Equal(2, result.Excluded.Count);
        Assert.All(result.Excluded, row => Assert.Contains("ambiguous", row.Reason));
    }

    [Fact]
    public void CacheReusesOnlyUnchangedSummariesAndPrunesMissingFiles()
    {
        var cache = new RunSummaryCache();
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var data = Data;
            string path = Path.Combine(dir.FullName, "one.plab");
            TraceFile.WriteToFile(path, data.Metadata, data.QpcFrequency, data.Events);
            var first = Assert.Single(cache.Load(dir.FullName));
            Assert.Equal("0201", first.Metadata.UsbRevision);
            Assert.Equal("A", first.Metadata.DeviceIdentity);
            Assert.Empty(first.Metrics.IntervalsMs);
            Assert.Same(first, Assert.Single(cache.Load(dir.FullName)));
            File.WriteAllText(Path.Combine(dir.FullName, "bad.plab"), "x");
            TraceFile.WriteToFile(path, data.Metadata with { Label = "different" }, data.QpcFrequency, data.Events);
            Assert.Equal("different", Assert.Single(cache.Load(dir.FullName)).Metadata.Label);
            Assert.Throws<OperationCanceledException>(() => cache.Load(dir.FullName, new CancellationToken(true)));
            File.Delete(path);
            Assert.Empty(cache.Load(dir.FullName));
        }
        finally { dir.Delete(true); }
    }
}
