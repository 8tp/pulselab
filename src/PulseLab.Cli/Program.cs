using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PulseLab.Core;
using PulseLab.Windows.Capture;
using PulseLab.Windows.Devices;
using PulseLab.Windows.System;

namespace PulseLab.Cli;

internal static class Program
{
    private static readonly string AppVersion = typeof(Program).Assembly.GetName().Version!.ToString(3);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        if (args.Length == 0)
        {
            PrintHelp();
            return 2;
        }

        if (args[0] is "--help" or "-h" or "help")
        {
            PrintHelp();
            return 0;
        }

        if (args[0] is "--version" or "version")
        {
            Console.WriteLine($"pulselab {AppVersion}");
            return 0;
        }

        try
        {
            return args[0].ToLowerInvariant() switch
            {
                "devices" => RunDevices(args.Contains("--details")),
                "buttons" => RunButtons(args[1..]),
                "capture" => RunCapture(args[1..]),
                "analyze" => RunAnalyze(args[1..]),
                "make-trace" => RunMakeTrace(args[1..]),
                "interrupts" => RunInterrupts(args[1..]),
                "usb-activity" => RunUsbTiming(args[1..]),
                "verify-affinity" or "--verify-affinity" => VerifyAffinity(args[1..]),
                "reaction-analyze" => AnalyzeReaction(args[1..]),
                "display" => RunDisplay(),
                "usb" => RunUsb(args.Contains("--details")),
                _ => Unknown(args[0]),
            };
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or InvalidDataException or TimeoutException or NotSupportedException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Console.Error.WriteLine("error: " + ex.Message);
            return 1;
        }
    }

    private static int VerifyAffinity(string[] args)
    {
        if (args.Length != 0 && args is not ["--out", _]) throw new ArgumentException("Expected [--out report.json].");
        var report = new
        {
            RecordedUtc = DateTimeOffset.UtcNow, UptimeMilliseconds = Environment.TickCount64,
            Scope = "Configured policy vs allocated IRQ masks. Only exact group 0 masks are compared. Execution on a CPU is not verified.",
            Devices = AffinityVerification.Read(),
        };
        string json = JsonSerializer.Serialize(report, JsonOptions);
        if (args.Length == 0) Console.WriteLine(json);
        else
        {
            using var output = new StreamWriter(File.Open(args[1], FileMode.CreateNew, FileAccess.Write));
            output.Write(json);
        }
        return 0;
    }

    private static int AnalyzeReaction(string[] args)
    {
        if (args is not ([_] or [_, "--csv", _])) throw new ArgumentException("Expected session.json [--csv out.csv].");
        var session = ReactionSession.Parse(File.ReadAllText(args[0]));
        if (args.Length == 3)
        {
            using var writer = new StreamWriter(File.Open(args[2], FileMode.CreateNew, FileAccess.Write));
            writer.Write(session.ToCsv());
        }
        Console.WriteLine(JsonSerializer.Serialize(new { session.Stats, session.FalseStarts, session.Missed, session.Clock, session.Display, session.Settings }, JsonOptions));
        return 0;
    }

    private static int RunDisplay()
    {
        Console.WriteLine(JsonSerializer.Serialize(DisplayProbe.Read(), JsonOptions));
        return 0;
    }

    private static int RunUsbTiming(string[] args)
    {
        using var cancel = new CancellationTokenSource();
        void OnCancel(object? sender, ConsoleCancelEventArgs e) { e.Cancel = true; cancel.Cancel(); }
        Console.CancelKeyPress += OnCancel;
        try
        {
            int seconds = GetInt(args, "--seconds", 10);
            string? selection = null;
            if (TryGetOption(args, "--device", out _))
            {
                int index = GetInt(args, "--device", -1);
                var device = MouseDevices.Enumerate().SingleOrDefault(d => d.Index == index)
                    ?? throw new ArgumentException("Unknown mouse. Run devices in an interactive session.");
                selection = UsbTimingProbe.CollectionKey(device);
            }
            Console.Error.WriteLine($"Recording {seconds} s. Alternate motion with rest. No packet pairing.");
            var report = UsbTimingProbe.Measure(seconds, cancel.Token, selection);
            string json = JsonSerializer.Serialize(report);
            if (GetString(args, "--out", null) is string path)
            {
                using var output = new StreamWriter(File.Open(path, FileMode.CreateNew, FileAccess.Write));
                output.Write(json);
            }
            else Console.WriteLine(json);
            Console.Error.WriteLine(report.Scope);
            if (report.Motion is { } motion)
                Console.Error.WriteLine($"Motion windows {motion.WithMotion}/{motion.Windows}, also USB {motion.WithMotionAndUsb}, also APC {motion.WithMotionAndApc}. USB without direct motion {motion.WithoutMotionWithUsb} windows. Device interrupt IN: {report.DeviceInterruptTicks?.Length.ToString() ?? "unavailable"}.");
            Console.Error.WriteLine($"USB bulk/interrupt {report.UsbTicks.Length}, Win32k mouse APC {report.MouseApcTicks.Length}, direct WM_INPUT {report.ReceiptTicks.Length}, buffered {report.Buffered}. Incomplete: {report.Incomplete}");
            return 0;
        }
        catch (OperationCanceledException) { return 130; }
        catch (System.ComponentModel.Win32Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
        finally { Console.CancelKeyPress -= OnCancel; }
    }

    private static int Unknown(string command)
    {
        Console.Error.WriteLine($"error: unknown command '{command}'. Run 'pulselab --help'.");
        return 2;
    }

    private static int RunButtons(string[] args)
    {
        if (args is not [_] and not [_, "--device", _])
            throw new ArgumentException("Expected buttons FILE [--device N].");
        var trace = TraceFile.ReadFromFile(args[0]);
        int id = GetInt(args, "--device", trace.Metadata.DeviceId);
        if (trace.Events.Count > 0 && !trace.Events.Any(e => e.DeviceId == id && e.Source == InputSource.Mouse))
            throw new ArgumentException("No mouse reports for this device in the trace.");
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            trace.QueueErrors, trace.DamagedReports, trace.OverflowCount,
            Result = ButtonLab.Replay(trace, id),
        }, JsonOptions));
        return 0;
    }

    private static int RunDevices(bool details)
    {
        IReadOnlyList<MouseDeviceInfo> devices = MouseDevices.Enumerate();
        Console.WriteLine($"Raw Input mouse collections: {devices.Count}");
        foreach (MouseDeviceInfo device in devices)
        {
            Console.WriteLine($"  [{device.Index}] {device.DisplayName}");
            var info = UsbMapProbe.Describe(device);
            Console.WriteLine($"        {info.HidProduct} · USB REV {info.Revision ?? "-"} · bcdDevice {info.BcdDevice ?? "-"} · HID {info.HidVersion ?? "-"}");
            if (!details) continue;
            Console.WriteLine($"        {device.RawPath}");
            Console.WriteLine(JsonSerializer.Serialize(UsbMapProbe.InspectMouse(device).GetAwaiter().GetResult(), JsonOptions));
        }

        if (devices.Count == 0)
        {
            Console.WriteLine("  (none found)");
            Console.WriteLine("  Raw Input sees no mouse collections in this session. Non-interactive sessions");
            Console.WriteLine("  (for example an SSH service session) have no desktop input; run from the");
            Console.WriteLine("  logged-in desktop instead.");
        }

        return 0;
    }

    private static int RunCapture(string[] args)
    {
        if (HasFlag(args, "--help") || HasFlag(args, "-h"))
        {
            PrintHelp();
            return 0;
        }

        double seconds = GetDouble(args, "--seconds", 10.0);
        int deviceIndex = GetInt(args, "--device", -1);
        string outPath = GetString(args, "--out", null) ?? $"pulselab-{DateTime.Now:yyyyMMdd-HHmmss}.plab";
        double? targetRate = GetNullableDouble(args, "--rate");
        string? label = GetString(args, "--label", null);
        string load = GetString(args, "--load", null) ?? RunStore.DefaultLoad;
        bool compress = !HasFlag(args, "--raw");

        if (seconds is <= 0 or > 600)
        {
            throw new ArgumentException("--seconds must be greater than 0 and at most 600.");
        }

        using var session = new MouseCaptureSession();
        session.Start();

        IReadOnlyList<MouseDeviceInfo> devices = session.Devices;
        Console.WriteLine($"Raw Input mouse collections: {devices.Count}");
        foreach (MouseDeviceInfo device in devices)
        {
            Console.WriteLine($"  [{device.Index}] {device.DisplayName}");
        }

        if (devices.Count == 0)
        {
            Console.WriteLine("  Note: no Raw Input mouse collections are visible in this session (SSH/service");
            Console.WriteLine("  sessions have no desktop input). The capture will record zero events.");
        }

        if (deviceIndex >= 0 && devices.All(d => d.Index != deviceIndex))
        {
            throw new ArgumentException($"No mouse with index {deviceIndex}. Run 'pulselab devices' to list them.");
        }

        string target = deviceIndex >= 0
            ? devices.First(d => d.Index == deviceIndex).DisplayName
            : "all mice (analyzer uses the busiest)";
        Console.WriteLine($"Recording {seconds:0.#} s from {target}. Move the mouse in circles.");
        Console.WriteLine("Nothing is shown until it ends, because drawing would delay some reports.");

        // Switching garbage collection off can itself pause the program. Let the reports that wait during that pause pass first.
        session.PrepareRecording(longRun: true);
        Thread.Sleep(500);
        session.StartRecording(deviceIndex);
        Thread.Sleep(TimeSpan.FromSeconds(seconds));
        CaptureResult result = session.StopRecording();

        DeliveryStats metrics = DeliveryAnalysis.Run(
            result.Events, result.QpcFrequency, result.DurationTicks, result.QueueErrors, result.DamagedReports);

        // Without a report nobody knows which of several mice was meant.
        int? measured = deviceIndex >= 0 ? deviceIndex : metrics.ReportCount > 0 ? metrics.PrimaryDeviceId : null;
        MouseDeviceInfo? primary = result.Devices.FirstOrDefault(d => d.Index == measured);
        var hardware = UsbMapProbe.Describe(primary);
        IReadOnlyList<UsbChainNode> way = primary == null ? [] : UsbChain.PathTo(UsbChain.Read(), UsbChain.NodeId(primary));
        var metadata = new TraceMetadata
        {
            DeviceIdentity = hardware.Identity,
            UsbRevision = hardware.Revision,
            UsbBcdDevice = hardware.BcdDevice,
            HidVersion = hardware.HidVersion,
            HidProduct = hardware.HidProduct,
            UsbRoute = primary == null ? null : UsbChain.Route(way),
            PortRateHz = way.Count > 0 ? way[^1].PollingHz : null,
            DeviceName = primary?.DisplayName ?? "All mice",
            DeviceId = measured ?? 0,
            TargetRateHz = targetRate,
            Label = label,
            AppVersion = AppVersion,
            CreatedUtc = DateTimeOffset.UtcNow,
            Load = load,
            ScoreVersion = Scoring.TimingVersion,
        };

        // Only now is it known which mouse this was, and with it how often its port is asked.
        metrics = DeliveryAnalysis.Run(
            result.Events, result.QpcFrequency, result.DurationTicks, result.QueueErrors, result.DamagedReports, metadata.PortRateHz);

        TraceFile.WriteToFile(
            outPath, metadata, result.QpcFrequency, result.Events,
            result.DurationTicks, result.QueueErrors, result.DamagedReports, result.OverflowCount, compress);

        RunIssue flags = RunIssues.Find(metrics, targetRate, metadata.PortRateHz);
        if (result.OverflowCount > 0)
        {
            flags |= RunIssue.ReportsLost;
        }

        WriteSidecarCsv(outPath, metrics, flags, metadata);

        PrintSummary(metrics, flags, metadata, outPath, result.QueueErrors, result.DamagedReports);
        if (result.AbsoluteReports > 0)
            Console.WriteLine("Note           : This mouse sends positions instead of movement, as in a remote desktop or a virtual machine. PulseLab cannot measure that.");
        if (measured is int id ? result.Unplugged.Contains(id) : result.Unplugged.Count > 0)
            Console.WriteLine("Note           : The mouse was unplugged during the recording. Do not use these numbers.");
        return 0;
    }

    private static int RunAnalyze(string[] args)
    {
        string? path = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("analyze needs a trace file: pulselab analyze <file.plab> [--json]");
        }

        TraceData data = TraceFile.ReadFromFile(path);
        DeliveryStats metrics = data.Analyze();
        RunIssue flags = RunIssues.Find(data, metrics);

        if (HasFlag(args, "--json"))
        {
            ScoreResult scoreResult = Scoring.Timing(metrics, flags, data.Metadata.TargetRateHz);
            var payload = new
            {
                file = Path.GetFileName(path), // the folder holds the Windows user name
                metadata = data.Metadata,
                eventCount = data.Events.Count,
                compressed = data.Compressed,
                issues = flags,
                notes = RunIssues.Describe(flags),
                score = scoreResult,
                metrics,
            };
            Console.WriteLine(JsonSerializer.Serialize(payload, JsonOptions));
            return 0;
        }

        PrintSummary(metrics, flags, data.Metadata, path, data.QueueErrors, data.DamagedReports);
        return 0;
    }

    private static int RunMakeTrace(string[] args)
    {
        string preset = (GetString(args, "--preset", null) ?? "steady").ToLowerInvariant();
        SyntheticProfile profile = preset switch
        {
            "steady" => SyntheticProfile.Steady,
            "jittery" => SyntheticProfile.Jittery,
            "bursty" => SyntheticProfile.Bursty,
            "dropping" => SyntheticProfile.Dropping,
            _ => throw new ArgumentException($"Unknown preset '{preset}'. Use steady, jittery, bursty or dropping."),
        };

        double rate = GetDouble(args, "--rate", 1000.0);
        double seconds = GetDouble(args, "--seconds", 10.0);
        int seed = GetInt(args, "--seed", 12345);
        string outPath = GetString(args, "--out", null) ?? $"demo-{preset}-{(int)Math.Round(rate)}.plab";

        IReadOnlyList<InputEvent> events = SyntheticTrace.GenerateMouse(rate, seconds, profile, seed);
        var metadata = new TraceMetadata
        {
            DeviceName = $"Synthetic {preset} at {rate:0} Hz",
            DeviceId = 0,
            TargetRateHz = rate,
            Label = "synthetic",
            AppVersion = AppVersion,
            CreatedUtc = DateTimeOffset.UtcNow,
            Load = RunStore.DefaultLoad,
            ScoreVersion = Scoring.TimingVersion,
        };

        TraceFile.WriteToFile(outPath, metadata, SyntheticTrace.DefaultQpcFrequency, events, 0, 0, 0, 0, compress: true);
        TraceData data = TraceFile.ReadFromFile(outPath);
        DeliveryStats metrics = data.Analyze();
        RunIssue flags = RunIssues.Find(metrics, rate);
        PrintSummary(metrics, flags, metadata, outPath, 0, 0);
        return 0;
    }

    private static int RunUsb(bool details)
    {
        IReadOnlyList<UsbNode> roots = UsbMapProbe.Enumerate();
        if (roots.Count == 0)
        {
            Console.WriteLine("No USB controllers were found in the device tree.");
            return 0;
        }

        foreach (UsbNode root in roots)
        {
            PrintUsbNode(root, 0, details);
        }

        Console.WriteLine();
        IReadOnlyList<UsbChainNode> chain = UsbChain.Read();
        foreach (UsbChainNode controller in chain)
        {
            Console.WriteLine($"{controller.Name}: {controller.Attach}, free ports {controller.FreePorts?.ToString() ?? "unknown"}");
        }

        foreach (MouseDeviceInfo mouse in MouseDevices.Enumerate())
        {
            var path = UsbChain.PathTo(chain, UsbChain.NodeId(mouse));
            Console.WriteLine($"{mouse.DisplayName}: " + (path.Count == 0 ? "not on USB" : string.Join(" < ", path.Reverse().Select(n => n.Name))));
            foreach (UsbAdvice advice in UsbChain.Advise(chain, UsbChain.NodeId(mouse)))
            {
                Console.WriteLine($"  {advice.Kind} {advice.About}");
            }
        }

        return 0;
    }


    /// <summary>An instance ID can hold a serial number, so by default only the part that names the model is printed.</summary>
    private static string Model(string id) => string.Join('\\', id.Split('\\').Take(2));

    private static void PrintUsbNode(UsbNode node, int depth, bool ids)
    {
        string kind = node.Kind switch
        {
            UsbNodeKind.Controller => "CONTROLLER",
            UsbNodeKind.RootHub => "ROOT HUB",
            UsbNodeKind.Hub => "HUB",
            UsbNodeKind.Interface => "INTERFACE",
            _ => "DEVICE",
        };
        string service = AffinityService.ReadServiceName(node.Id) ?? string.Empty;
        Console.WriteLine($"{new string(' ', depth * 2)}[{kind}] {node.Name}" + (service.Length > 0 ? $"  ({service})" : string.Empty));
        var details = new List<string>();
        if (!string.IsNullOrEmpty(node.Location))
        {
            details.Add(node.Location);
        }

        if (!string.IsNullOrEmpty(node.LinkSpeed))
        {
            details.Add(node.LinkSpeed);
        }

        if (node.PollingHz is int hz)
        {
            details.Add($"{hz} Hz interrupt");
        }

        if (!string.IsNullOrEmpty(node.PortType))
        {
            details.Add(node.PortType);
        }

        Console.WriteLine($"{new string(' ', depth * 2 + 2)}{(ids ? node.Id : Model(node.Id))}" + (details.Count > 0 ? "  ·  " + string.Join("  ·  ", details) : string.Empty));
        foreach (UsbNode child in node.Children)
        {
            PrintUsbNode(child, depth + 1, ids);
        }
    }

    private static int RunInterrupts(string[] args)
    {
        if (HasFlag(args, "--help") || HasFlag(args, "-h"))
        {
            PrintHelp();
            return 0;
        }

        double seconds = GetDouble(args, "--seconds", 10.0);
        if (seconds is < 1 or > 60)
        {
            throw new ArgumentException("--seconds must be between 1 and 60.");
        }

        string? outPath = GetString(args, "--out", null);
        bool json = HasFlag(args, "--json");
        Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Recording DPC and ISR events for {seconds:0.#} s. Move the mouse in circles. Needs administrator rights."));

        InterruptProbeResult result = InterruptProbe.Measure(seconds);
        if (!result.Success || result.Report == null)
        {
            Console.Error.WriteLine("error: " + (result.Error ?? "measurement failed"));
            return 1;
        }

        string serialized = InterruptReportJson.Serialize(result.Report);
        if (outPath != null)
        {
            string? directory = Path.GetDirectoryName(Path.GetFullPath(outPath));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(outPath, serialized);
        }

        if (json)
        {
            Console.WriteLine(serialized);
            return 0;
        }

        PrintInterruptSummary(result.Report);
        return 0;
    }

    private static void PrintInterruptSummary(InterruptReport report)
    {
        var inv = CultureInfo.InvariantCulture;
        double oneCore = report.DurationSeconds > 0 ? report.TotalMs / (report.DurationSeconds * 1000.0) : 0.0;
        Console.WriteLine();
        Console.WriteLine(string.Create(inv, $"Measured       : {report.DurationSeconds:0.0} s on {report.CollectedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}  |  {report.DpcCount:N0} DPC + {report.IsrCount:N0} ISR events  |  {report.EventsLost:N0} events and {report.BuffersLost:N0} buffers lost"));
        Console.WriteLine(string.Create(inv, $"DPC + ISR time : {report.TotalMs:0.0} ms  ({report.TotalDpcMs:0.0} ms DPC, {report.TotalIsrMs:0.0} ms ISR)  |  {oneCore * 100.0:0.0}% of one core  |  longest event {report.MaxEventMs:0.000} ms"));
        Console.WriteLine();

        Console.WriteLine("Drivers by DPC/ISR time");
        Console.WriteLine("  driver                   DPC       ISR       total       max     share");
        foreach (InterruptDriverStat d in report.Drivers)
        {
            Console.WriteLine(string.Create(inv, $"  {d.Driver,-24} {d.DpcCount,7:N0}  {d.IsrCount,7:N0}  {d.TotalMs,8:0.000} ms  {d.MaxMs,7:0.000} ms  {d.ShareOfTotal * 100.0,5:0.0}%"));
        }

        Console.WriteLine();
        Console.WriteLine("Findings");
        foreach (InterruptFinding finding in report.Findings)
        {
            Console.WriteLine($"  [{finding.Level,-4}] {finding.Title}");
            Console.WriteLine($"         {finding.Detail}");
        }

        Console.WriteLine();
        Console.WriteLine("Busiest cores");
        foreach (InterruptCpuStat cpu in report.Cpus.OrderByDescending(static c => c.TotalMs).ThenBy(static c => c.Cpu).Take(8))
        {
            Console.WriteLine(string.Create(inv, $"  CPU {cpu.Cpu,2}: {cpu.TotalMs,8:0.000} ms  (DPC {cpu.DpcMs:0.000} ms / {cpu.DpcCount:N0}, ISR {cpu.IsrMs:0.000} ms / {cpu.IsrCount:N0})"));
        }

        if (report.Suggestion is InterruptLayoutSuggestion suggestion)
        {
            Console.WriteLine();
            Console.WriteLine(string.Create(inv, $"Low-activity CPUs: {string.Join(", ", suggestion.SuggestedCpus)}  (current: {suggestion.CurrentPlacement})"));
            Console.WriteLine("  " + suggestion.Rationale);
        }
    }

    private static void WriteSidecarCsv(string tracePath, DeliveryStats metrics, RunIssue flags, TraceMetadata metadata)
    {
        try
        {
            ScoreResult score = Scoring.Timing(metrics, flags, metadata.TargetRateHz);
            string csvPath = Path.ChangeExtension(tracePath, null) + "_summary.csv";
            File.WriteAllText(csvPath, RunReport.BuildSummaryCsv(metrics, score, flags));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("warning: could not write metrics sidecar: " + ex.Message);
        }
    }

    private static void PrintSummary(
        DeliveryStats m, RunIssue flags, TraceMetadata meta, string? file, int queueErrors, int damagedReports)
    {
        var inv = CultureInfo.InvariantCulture;

        Console.WriteLine();
        if (file != null)
        {
            Console.WriteLine($"Trace          : {file}");
        }

        Console.WriteLine(string.Create(inv, $"Device         : {meta.DeviceName ?? "(unknown)"} (id {m.PrimaryDeviceId})"));
        Console.WriteLine(string.Create(inv, $"Recorded       : {meta.CreatedUtc:yyyy-MM-dd HH:mm:ss} UTC  |  {m.CaptureDurationMs / 1000.0:0.000} s  |  {m.ReportCount} reports"));
        if (m.ReportsPerDevice.Count > 1)
        {
            Console.WriteLine($"Per mouse      : {string.Join(", ", m.ReportsPerDevice)}");
        }

        Console.WriteLine();
        Console.WriteLine("Reports as Windows delivered them");
        Console.WriteLine(string.Create(inv, $"  rate                 : {m.PeriodRateHz:0.0} Hz{(m.KnownRate ? "" : " (measured)")}  ({m.PeriodMs:0.000} ms)"));
        Console.WriteLine(string.Create(inv, $"  median / middle 50 % : {m.MedianMs:0.000} / {m.IqrMs:0.000} ms"));
        Console.WriteLine(string.Create(inv, $"  timing error         : {m.TimingError * 100.0:0.0}%"));
        Console.WriteLine(string.Create(inv, $"  p01 / p99 / p99.9    : {m.P01Ms:0.000} / {m.P99Ms:0.000} / {m.P999Ms:0.000} ms"));
        Console.WriteLine(string.Create(inv, $"  longest              : {m.LongestMs:0.000} ms"));
        Console.WriteLine(string.Create(inv, $"  under .5x / over 3x  : {m.EarlyShare * 100.0:0.00}% / {m.FarLateShare * 100.0:0.00}%"));
        Console.WriteLine(string.Create(inv, $"  late / early         : {m.LateCount} / {m.EarlyCount}"));
        Console.WriteLine(string.Create(inv, $"  late reports         : {m.LateMovingCount} while moving, {m.LatePausedCount} around a pause"));
        Console.WriteLine(string.Create(inv, $"  reports per second   : {m.ReportRateHz:0.0}  (whole recording {m.WindowRateHz:0.0})"));
        Console.WriteLine(string.Create(inv, $"  timed intervals      : {m.IntervalCount} of {Math.Max(m.ReportCount - 1, 0)}  (left out: buffered {m.SkippedQueuedCount}, clock {m.SkippedClockCount})"));
        Console.WriteLine(string.Create(inv, $"  buffered             : {m.BufferedShare * 100.0:0.00}%  (reports {m.BufferedReportCount}, largest batch {m.LargestBatch})"));
        if (queueErrors > 0 || damagedReports > 0)
        {
            Console.WriteLine($"  read errors          : {queueErrors} in the queue, {damagedReports} damaged reports");
        }

        Console.WriteLine(string.Create(inv, $"  timed one by one     : {(m.TimingTrusted ? "enough" : "too few")}"));
        Console.WriteLine();
        Console.WriteLine("Issues");
        Console.WriteLine($"  {(flags == RunIssue.None ? "none" : flags.ToString())}");
        foreach (string note in RunIssues.Describe(flags))
        {
            Console.WriteLine("  - " + note);
        }

        ScoreResult score = Scoring.Timing(m, flags, meta.TargetRateHz);
        Console.WriteLine();
        Console.WriteLine($"Score ({score.Version})");
        Console.WriteLine($"  {score.Text(inv)} / 10   status: {score.Status}");
        foreach (ScorePart part in score.Parts)
        {
            Console.WriteLine(string.Create(inv, $"  {part.Name,-18} {part.Points,6:0.00}  ({part.Shown})"));
        }

        foreach (string note in score.Notes)
        {
            Console.WriteLine("  note: " + note);
        }
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
            pulselab - mouse report timing for Windows

            Usage:
              pulselab devices [--details]
                  List Raw Input collections. Details can include serial and container identifiers.

              pulselab capture [--seconds 10] [--device N] [--rate HZ] [--load Idle|Desktop|Gaming] [--out FILE]
                              [--label TEXT] [--raw]
                  Record a Raw Input mouse session (all mice when --device is omitted), write a .plab trace
                  and a _summary.csv next to it.

              pulselab buttons <FILE> [--device N]
                  Replay button and wheel reports as JSON. Defaults to the saved device.

              pulselab analyze <FILE> [--json]
                  Recompute metrics from a saved trace. Use --json for machine-readable output.

              pulselab make-trace --preset steady|jittery|bursty|dropping [--rate 1000] [--seconds 10]
                                  [--seed 12345] [--out FILE]
                  Generate a deterministic synthetic trace (no hardware needed).

              pulselab verify-affinity [--out report.json]  (read-only allocated IRQ comparison)
              pulselab usb [--details]
                  Print the USB tree of this PC. Details add device IDs, which can hold serial numbers.
              pulselab reaction-analyze session.json [--csv out.csv]    (software reaction time, ms)
              pulselab display    (active signal modes, GPU driver and HAGS preference as JSON)
              pulselab usb-activity [--device N] [--seconds 1..15] [--out activity.json]  (administrator)

              pulselab interrupts [--seconds 10] [--json] [--out FILE]
                  Record the DPC and ISR time of the kernel (needs administrator rights),
                  attribute it to drivers, show driver activity and rank CPUs by measured work.

            What it measures:
              The time between mouse reports when they reach a program. It says nothing about the
              sensor, the time inside the mouse, or the time from a click to the screen.
            """);
    }

    private static bool HasFlag(string[] args, string name) =>
        args.Any(a => a.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static bool TryGetOption(string[] args, string name, out string? value)
    {
        value = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal)
                    ? args[i + 1]
                    : string.Empty;
                return true;
            }

            if (args[i].StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
            {
                value = args[i][(name.Length + 1)..];
                return true;
            }
        }

        return false;
    }

    private static string? GetString(string[] args, string name, string? fallback) =>
        TryGetOption(args, name, out string? value) ? value : fallback;

    private static double GetDouble(string[] args, string name, double fallback)
    {
        double? value = GetNullableDouble(args, name);
        return value ?? fallback;
    }

    private static double? GetNullableDouble(string[] args, string name)
    {
        if (!TryGetOption(args, name, out string? raw))
        {
            return null;
        }

        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value))
        {
            throw new ArgumentException($"invalid number for {name}: '{raw}'");
        }

        return value;
    }

    private static int GetInt(string[] args, string name, int fallback)
    {
        if (!TryGetOption(args, name, out string? raw))
        {
            return fallback;
        }

        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
        {
            throw new ArgumentException($"invalid integer for {name}: '{raw}'");
        }

        return value;
    }
}
