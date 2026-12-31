using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PulseLab.App.Views;
using PulseLab.Core;
using PulseLab.Windows.System;

namespace PulseLab.App;

/// <summary>
/// Headless preview renderer: <c>PulseLab.exe --render-preview out.png [--preset result|sheet|empty|…] [--theme dark|light]
/// [--locale de] [--width 1280] [--height 820] [--scale 1.5]</c>.
///
/// It builds the real window content, lays it out at an exact size without ever showing a window on
/// the desktop, feeds it deterministic showcase data and writes a PNG. That makes the UI inspectable
/// on a build machine or over SSH, independent of the monitor's DPI or resolution.
/// </summary>
internal static class PreviewRenderer
{
    private static readonly string[] Pages = ["buttons", "reaction", "runs", "power", "usb", "interrupts", "usb-activity", "usb-late", "try", "test", "test-open"];
    private static readonly string[] Presets = ["result", "stall", "zoom", "sheet", "empty", "picker", "settings", "recording", "auto", "mouse-info", "usb-try", .. Pages];

    public static int Run(string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine("usage: PulseLab --render-preview <out.png> [--preset " + string.Join("|", Presets) + "] [--theme dark|light] [--locale CODE] [--width N] [--height N] [--scale N]");
            return 2;
        }

        string outPath = Path.GetFullPath(args[0]);
        string preset = "result";
        double width = 1280;
        double height = 820;
        double scale = 1.5;
        string themeId = ThemeManager.Dark;
        string locale = Loc.EnglishCode;

        for (int i = 1; i < args.Length - 1; i++)
        {
            string value = args[i + 1];
            switch (args[i])
            {
                case "--preset":
                    preset = value.ToLowerInvariant();
                    i++;
                    break;
                case "--width":
                    width = double.Parse(value, CultureInfo.InvariantCulture);
                    i++;
                    break;
                case "--height":
                    height = double.Parse(value, CultureInfo.InvariantCulture);
                    i++;
                    break;
                case "--scale":
                    scale = double.Parse(value, CultureInfo.InvariantCulture);
                    i++;
                    break;
                case "--theme":
                    themeId = value;
                    i++;
                    break;
                case "--locale":
                    locale = value;
                    i++;
                    break;
            }
        }

        if (themeId is not (ThemeManager.Dark or ThemeManager.Light) || !Presets.Contains(preset))
        {
            Console.Error.WriteLine($"unknown theme '{themeId}' or preset '{preset}'. Presets: {string.Join(", ", Presets)}");
            return 2;
        }

        if (!Loc.IsSupported(locale))
        {
            Console.Error.WriteLine($"unknown locale '{locale}'. Available: {string.Join(", ", Loc.Languages.Select(static l => l.Code))}, {Loc.PseudoCode}");
            return 2;
        }

        Loc.SetLanguage(locale);
        ThemeManager.Initialize(themeId);

        try
        {
            if (preset == "mouse-info")
            {
                var info = new MouseInfoView(new(0, 0, "", "", "", SampleMouse));
                info.SetValue(System.Windows.Documents.TextElement.FontFamilyProperty, Application.Current.FindResource("Ui"));
                info.SetValue(System.Windows.Documents.TextElement.FontSizeProperty, 13.0);
                info.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextBrush");
                info.Display(new("USB", SampleMouse, "0102", "0001:0002", null, null,
                    "0102", "0102", "High-Speed (480 Mbps)", 8000, null, null), true, false);
                Layout(info, width, height);
                RenderVisual(info, width, height, scale, outPath);
                return 0;
            }

            if (preset == "sheet")
            {
                SheetView.Save(SheetView.Render(new TraceView(BuildShowcase())), outPath);
                return 0;
            }

            if (preset == "recording")
            {
                RenderRecording(outPath, width, height, scale);
                return 0;
            }

            var window = new MainWindow();
            window.MousePage.ShowSetupForPreview(SampleUsb());
            if (preset is "picker" or "settings")
            {
                FrameworkElement pane = preset == "picker" ? window.MousePage.PickerPane : window.SettingsPane;
                (preset == "picker" ? window.MousePage.PickerPopup : window.SettingsPopup).Child = null;
                Layout(pane, width, height);
                RenderVisual(pane, width, height, scale, outPath);
                window.Close();
                return 0;
            }

            var root = Detach(window);
            if (Pages.Contains(preset)) window.ShowPageForPreview(preset);
            if (preset == "buttons") window.MousePage.ShowButtonsForPreview();
            if (preset is "usb-activity" or "usb-late") window.MousePage.ShowTimingForPreview(zoom: preset == "usb-late");
            if (preset is "result" or "stall" or "zoom")
            {
                var (data, matching, path) = BuildShowcaseWithMatches();
                if (preset == "stall")
                {
                    var events = data.Events.Select((e, i) => i < 16000 ? e : e with { Ticks = e.Ticks + data.QpcFrequency * 2 }).ToArray();
                    data = data with { Events = events, CaptureDurationTicks = data.CaptureDurationTicks + data.QpcFrequency * 2 };
                }

                window.MousePage.ShowTraceForPreview(data, preset == "stall" ? null : matching, path);
                Layout(root, width, height);
                if (preset == "zoom") window.MousePage.Result.SelectLateForPreview(1);
            }

            if (preset == "auto") window.MousePage.ShowTraceForPreview(BuildSlowPort(), null, "showcase-auto.plab");
            if (preset == "usb-try") window.ShowPageForPreview("usb");
            Layout(root, width, height);
            if (preset == "usb-try")
            {
                window.UsbMapPage.DemonstrateForPreview();
                Layout(root, width, height);
            }

            RenderVisual(root, width, height, scale, outPath);
            window.Close();
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static void RenderRecording(string outPath, double width, double height, double scale)
    {
        var window = new RecordingWindow(() => { });
        try
        {
            var root = Detach(window);
            window.ShowRecording(7);
            Layout(root, width, height);
            RenderVisual(root, width, height, scale, outPath);
        }
        finally
        {
            window.MarkFinished();
            window.Close();
        }
    }

    private static FrameworkElement Detach(Window window)
    {
        var root = (FrameworkElement)window.Content;
        window.Content = null;

        // Detaching from the window drops its inherited Foreground/FontFamily, so restore them on the root.
        root.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextBrush");
        root.SetValue(System.Windows.Documents.TextElement.FontFamilyProperty, window.FontFamily);
        root.SetValue(System.Windows.Documents.TextElement.FontSizeProperty, window.FontSize);
        return root;
    }

    private static void Layout(FrameworkElement root, double width, double height)
    {
        root.Width = width;
        root.Height = height;
        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();
    }

    private static void RenderVisual(FrameworkElement root, double width, double height, double scale, string outPath)
    {
        int pixelWidth = (int)Math.Round(width * scale);
        int pixelHeight = (int)Math.Round(height * scale);

        // Draw the laid-out visual tree through a VisualBrush under a scale transform so vectors stay
        // crisp at the target pixel size regardless of the monitor's DPI.
        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(scale, scale));
            var brush = new VisualBrush(root)
            {
                Stretch = Stretch.None,
                AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top,
                ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(0, 0, width, height),
            };
            dc.DrawRectangle(brush, null, new Rect(0, 0, width, height));
            dc.Pop();
        }

        var bitmap = new RenderTargetBitmap(pixelWidth, pixelHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        string? directory = Path.GetDirectoryName(outPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        SheetView.Save(bitmap, outPath);
    }

    /// <summary>A name no product uses. Preview data is made up and must not look like a review.</summary>
    public const string SampleMouse = "Sample mouse A";

    /// <summary>A PC whose mouse is behind a hub, with a better port free.</summary>
    public static UsbNow SampleUsb()
    {
        const string Boot = @"USB\Class_03&SubClass_01&Prot_0";
        static UsbNode Node(UsbNodeKind kind, string name, int? hz = null, string type = "HIDClass", string codes = "", params UsbNode[] children)
        {
            var node = new UsbNode { Id = name, Name = name, Kind = kind, PollingHz = hz, Class = type, CompatibleIds = codes, LinkSpeed = "High-Speed (480 Mbps)", PortType = "external port" };
            node.Children.AddRange(children);
            return node;
        }

        static UsbNode Controller(string name, params UsbNode[] children) => Node(UsbNodeKind.Controller, name, children: Node(UsbNodeKind.RootHub, name + " root", children: children));

        static ListedMouse Mouse(int index, string name, int hz) => new(new(index, index, name, "", "", name), name, null, name, hz);

        return new(UsbChain.Build(
        [
            Controller("USB 3.20",
                Node(UsbNodeKind.Hub, "Monitor hub", children: [Node(UsbNodeKind.Device, SampleMouse, 8000, codes: Boot + "2"), Node(UsbNodeKind.Device, "Card reader", type: "USB", codes: @"USB\Class_08")]),
                Node(UsbNodeKind.Device, "Sample headset", 1000, "MEDIA"),
                Node(UsbNodeKind.Device, "Webcam", type: "Camera")),
            Controller("USB 3.10", Node(UsbNodeKind.Device, "Sample keyboard", 1000, codes: Boot + "1")),
        ], id => id == "USB 3.10" ? UsbAttach.Cpu : UsbAttach.Chipset, id => id switch { "USB 3.20 root" => 4, "USB 3.10 root" => 3, "Monitor hub" => 2, _ => null }),
        [Mouse(0, SampleMouse, 8000), Mouse(1, "Sample keyboard", 1000)]);
    }

    /// <summary>
    /// Deterministic 8,000 Hz stream of a mouse moving in circles, with up to five late reports.
    /// The third falls in a pause of the hand. More than five are spread over the run, without a pause.
    /// </summary>
    public static TraceData BuildShowcase(int seed = 11, string? deviceName = null, string label = "showcase", string? load = null, DateTimeOffset? createdUtc = null, int late = 5)
    {
        const long freq = SyntheticTrace.DefaultQpcFrequency;
        IReadOnlyList<InputEvent> baseEvents = SyntheticTrace.GenerateMouse(
            rateHz: 8000, seconds: 10, SyntheticProfile.Jittery, seed: seed, qpcFrequency: freq);

        (double At, double Ms)[] gaps = [(.113, .62), (.287, .48), (.452, .95), (.671, .55), (.842, .70)];
        var random = new Random(seed);
        if (late > gaps.Length)
            gaps = [.. Enumerable.Range(0, late).Select(i => ((i + .2 + random.NextDouble() * .6) / late, .4 + random.NextDouble() * .6))];
        bool pause = late is > 2 and <= 5;
        var events = new InputEvent[baseEvents.Count];
        long shift = 0;
        int next = 0, rest = (int)(baseEvents.Count * gaps[2].At);
        double angle = 0, carryX = 0, carryY = 0;
        for (int i = 0; i < baseEvents.Count; i++)
        {
            if (next < late && i == (int)(baseEvents.Count * gaps[next].At))
            {
                shift += (long)(gaps[next].Ms * freq / 1000);
                next++;
            }

            // A little over one turn per second, never at quite the same speed. Whole counts carry their remainder over.
            double t = i / 8000.0, speed = 9 + 1.6 * Math.Sin(t * 2.3 + seed) + .7 * Math.Sin(t * 11);
            angle += 2 * Math.PI * (1.25 + .18 * Math.Sin(t * .9 + seed)) / 8000;
            carryX += speed * Math.Cos(angle) + (random.NextDouble() - .5) * 1.6;
            carryY += speed * Math.Sin(angle) + (random.NextDouble() - .5) * 1.6;
            int dx = (int)Math.Round(carryX), dy = (int)Math.Round(carryY);
            (carryX, carryY) = (carryX - dx, carryY - dy);
            if (pause && (i == rest - 1 || i == rest)) (dx, dy) = (0, 0);
            events[i] = baseEvents[i] with { Ticks = baseEvents[i].Ticks + shift, Dx = dx, Dy = dy };
        }

        var usb = SampleUsb();
        long durationTicks = (events[^1].Ticks - events[0].Ticks) + (freq / 8000);

        return new TraceData
        {
            Metadata = new TraceMetadata
            {
                DeviceName = deviceName ?? SampleMouse,
                UsbRevision = "0100",
                UsbBcdDevice = "0100",
                HidVersion = "0100",
                UsbRoute = UsbChain.Route(usb.WayTo(usb.Mice[0])),
                DeviceId = 0,
                TargetRateHz = 8000,
                Label = label,
                AppVersion = UpdateService.CurrentVersion,
                CreatedUtc = createdUtc ?? new DateTimeOffset(2026, 12, 29, 17, 42, 10, TimeSpan.Zero),
                Load = load ?? RunStore.DefaultLoad,
                ScoreVersion = Scoring.TimingVersion,
                Activity = new PcActivity(4.2, 38.0, 10.0, 0.18, 0.06, 1.9, [new ProcessCpuInfo("explorer", 210.0), new ProcessCpuInfo("dwm", 180.0), new ProcessCpuInfo("chrome", 95.0)]),
            },
            QpcFrequency = freq,
            Events = events,
            CaptureDurationTicks = durationTicks,
        };
    }

    /// <summary>The same movement from a mouse that sends 1,000 reports a second through a port that allows 8,000, recorded on Auto.</summary>
    private static TraceData BuildSlowPort()
    {
        var fast = BuildShowcase(late: 0);
        var events = fast.Events.Chunk(8).Select((e, i) => e[^1] with { Dx = e.Sum(r => r.Dx), Dy = e.Sum(r => r.Dy), Batch = i }).ToArray();
        return fast with { Events = events, Metadata = fast.Metadata with { TargetRateHz = null, PortRateHz = 8000 } };
    }

    /// <summary>The sample run, two that can be compared with it and three that cannot.</summary>
    public static (TraceData Data, MatchingRuns Matching, string CurrentPath) BuildShowcaseWithMatches()
    {
        TraceData current = BuildShowcase();
        const string currentPath = "showcase-current.plab";
        // Model a pair of captures in memory only. Actual showcase files remain synthetic.
        RunSummary currentSummary = RunStore.Summarize(currentPath, current) with { Synthetic = false };

        TraceData peerA = BuildShowcase(seed: 3, label: "live-10s", createdUtc: new DateTimeOffset(2026, 12, 29, 17, 19, 0, TimeSpan.Zero));
        RunSummary peerASummary = RunStore.Summarize("showcase-peer-a.plab", peerA);

        TraceData older = BuildShowcase(seed: 7, label: "live-10s", createdUtc: new DateTimeOffset(2026, 12, 28, 20, 5, 0, TimeSpan.Zero));
        RunSummary peerBSummary = RunStore.Summarize("showcase-peer-b.plab", older);

        TraceData otherMouse = BuildShowcase(seed: 5, deviceName: "Sample mouse B", label: "live-10s", createdUtc: new DateTimeOffset(2026, 12, 29, 16, 0, 0, TimeSpan.Zero));
        RunSummary otherSummary = RunStore.Summarize("showcase-other-mouse.plab", otherMouse);

        TraceData synthetic = BuildShowcase(seed: 9, label: "synthetic", createdUtc: new DateTimeOffset(2026, 12, 29, 15, 0, 0, TimeSpan.Zero));
        RunSummary syntheticSummary = RunStore.Summarize("showcase-synthetic.plab", synthetic);

        var revision = peerASummary with { Path = "other-revision.plab", Metadata = peerASummary.Metadata with { UsbRevision = "0099" } };
        MatchingRuns matching = RunStore.Matching(currentSummary, [currentSummary, peerASummary, peerBSummary, otherSummary, syntheticSummary, revision]);
        return (current, matching, currentPath);
    }
}
