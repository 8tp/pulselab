using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using PulseLab.Core;
using PulseLab.Windows.Reaction;

namespace PulseLab.App.Views;

/// <summary>Colour-change reaction test: settings, the trials of one session, and saved sessions.</summary>
public partial class ReactionView : UserControl
{
    private sealed record SessionRow(string When, string Label, string Colors, string Median, string Score, string Count, ReactionSession Session);

    private static string Folder => Path.Combine(MouseView.DataDirectory, "Reaction");
    private ReactionSession? _current;
    private CancellationTokenSource? _run;
    private int _scan;

    public ReactionView()
    {
        InitializeComponent();
        Palette(FromPalette, FromBox);
        Palette(ToPalette, ToBox);
        FromBox.TextChanged += (_, _) => ColorsChanged();
        ToBox.TextChanged += (_, _) => ColorsChanged();
        Input.SelectionChanged += (_, _) => ColorsChanged();
        IsVisibleChanged += (_, _) => { if (!IsVisible) _scan++; };
    }

    private static SolidColorBrush Exact(string hex) => new((Color)ColorConverter.ConvertFromString(hex));

    private static void Palette(Panel panel, TextBox field)
    {
        foreach (string color in new[] { "#000000", "#FFFFFF", "#FF0000", "#00FF00", "#0000FF", "#FFBF00", "#00FFFF", "#FF00FF" })
        {
            var button = new Button { Style = (Style)Application.Current.FindResource("Flat"), Background = Exact(color), Height = 18, Padding = default, Margin = new(2, 0, 0, 0), ToolTip = color };
            button.Click += (_, _) => field.Text = color;
            AutomationProperties.SetName(button, color);
            panel.Children.Add(button);
        }
    }

    private void ColorsChanged()
    {
        string? from = ReactionSettings.ColorHex(FromBox.Text), to = ReactionSettings.ColorHex(ToBox.Text);
        FromColor.Background = from == null ? Brushes.Transparent : Exact(from);
        ToColor.Background = to == null ? Brushes.Transparent : Exact(to);
        Instructions.ToolTip = Loc.T("reaction.begin", Input.SelectedItem) + "\n\n" + Loc.T("reaction.protocol");
        bool valid = from != null && to != null && from != to;
        bool low = valid && ReactionSettings.Contrast(from!, to!) < 3;
        Contrast.Visibility = valid && !low ? Visibility.Collapsed : Visibility.Visible;
        Contrast.Text = Loc.T(low ? "reaction.low" : "reaction.colors");
    }

    private void Setup(IReadOnlyList<ReactionMonitor> monitors)
    {
        var previous = (Display.SelectedItem as ReactionMonitor)?.Display.Source;
        Display.ItemsSource = monitors;
        Display.SelectedItem = monitors.FirstOrDefault(m => m.Display.Source == previous) ?? monitors.FirstOrDefault();
        int input = Input.SelectedIndex;
        Input.ItemsSource = Enum.GetValues<ReactionInput>().Select(i => Loc.T("reaction." + i)).ToArray();
        Input.SelectedIndex = Math.Max(0, input);
        ColorsChanged();
        if (_current != null) Show(_current);
    }

    public async void Refresh()
    {
        int scan = ++_scan;
        Setup(ReactionWindow.Monitors());
        try
        {
            var history = await Task.Run(() =>
            {
                var saved = new List<ReactionSession>();
                if (Directory.Exists(Folder))
                {
                    foreach (string path in Directory.EnumerateFiles(Folder, "reaction-*.json"))
                    {
                        if (scan != Volatile.Read(ref _scan)) break;
                        try
                        {
                            if (new FileInfo(path).Length <= 1_000_000)
                                saved.Add(ReactionSession.Parse(File.ReadAllText(path)));
                        }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
                        { AppLog.Write("Reaction history", e); }
                    }
                }
                return saved.Where(s => s.Stats != null).OrderByDescending(s => s.StartedUtc).ToList();
            });
            if (scan == _scan) ShowHistory(history);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { Report(Loc.T("history.couldNotReadSavedRuns") + e.Message); }
    }

    private void RefreshClicked(object sender, RoutedEventArgs e) => Refresh();
    public void Shutdown() => _run?.Cancel();

    private void Report(string text)
    {
        Status.Text = text;
        Status.ToolTip = text.Length == 0 ? null : text;
        Status.SetResourceReference(TextBlock.ForegroundProperty, text.Length == 0 ? "DimBrush" : "BadBrush");
        if (text.Length == 0 && _current != null) ShowFacts(_current);
    }

    private void LoadSettings(ReactionSession session)
    {
        var s = session.Settings;
        FromBox.Text = s.Background;
        ToBox.Text = s.Stimulus;
        Count.Text = s.Trials.ToString(Loc.CurrentCulture);
        Minimum.Text = s.MinSeconds.ToString(Loc.CurrentCulture);
        Maximum.Text = s.MaxSeconds.ToString(Loc.CurrentCulture);
        Notes.Text = s.Label;
        Input.SelectedIndex = (int)s.Input;
        Display.SelectedItem = Display.Items.OfType<ReactionMonitor>().FirstOrDefault(m =>
            m.Display.Source == session.Display.Source && m.Display.Name == session.Display.Name);
        Show(session);
        Report(Display.SelectedItem == null ? Loc.T("reaction.missing") : "");
    }

    private static string FileName(ReactionSession session) =>
        "reaction-" + session.StartedUtc.ToLocalTime().ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);

    private async void Run(object sender, RoutedEventArgs e)
    {
        if (_run != null) return;
        if (Display.SelectedItem is not ReactionMonitor monitor) { Report(Loc.T("reaction.missing")); return; }
        string? from = ReactionSettings.ColorHex(FromBox.Text), to = ReactionSettings.ColorHex(ToBox.Text);
        if (from == null || to == null || from == to) { Report(Loc.T("reaction.colors")); return; }
        static double Seconds(string value) => double.TryParse(value.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out double result) ? result : double.NaN;
        int.TryParse(Count.Text, out int trials);
        var settings = new ReactionSettings(from, to, trials, Seconds(Minimum.Text), Seconds(Maximum.Text),
            (ReactionInput)Input.SelectedIndex, Notes.Text.Trim());
        try { settings.Validate(); }
        catch (ArgumentException) { Report(Loc.T("reaction.invalid")); return; }
        var window = Window.GetWindow(this);
        using var cancellation = new CancellationTokenSource();
        _run = cancellation;
        Report("");
        window.IsEnabled = false;
        try
        {
            var outcome = await ReactionWindow.RunAsync(monitor, settings, RenderFrame, cancellation.Token);
            if (outcome.Session is not { } session) { Report(Loc.T(outcome.Reason)); return; }
            Show(session);
            try
            {
                string json = session.ToJson();
                Directory.CreateDirectory(Folder);
                string path = Path.Combine(Folder, FileName(session) + ".json");
                using (var writer = new StreamWriter(File.Open(path, FileMode.CreateNew, FileAccess.Write))) writer.Write(json);
                Refresh();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            { Report(Loc.T("reaction.unsaved") + "  " + ex.Message); }
        }
        catch (Exception ex)
        {
            AppLog.Write("Reaction", ex);
            Report(Loc.T("reaction.failed") + "  " + ex.Message);
        }
        finally
        {
            _run = null;
            window.IsEnabled = true;
        }
    }

    private void Export(object sender, RoutedEventArgs e)
    {
        if (_current == null || sender is not Button { Tag: string extension }) return;
        var dialog = new SaveFileDialog
        {
            FileName = FileName(_current) + "." + extension, DefaultExt = "." + extension,
            Filter = $"{extension.ToUpperInvariant()}|*.{extension}",
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try { File.WriteAllText(dialog.FileName, extension == "csv" ? _current.ToCsv() : _current.ToJson()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Report(Loc.T("reaction.unsaved") + "  " + ex.Message); }
    }

    private static string Number(double n) => n.ToString("0.0", Loc.CurrentCulture);

    private void Show(ReactionSession session)
    {
        _current = session;
        Actions.IsEnabled = true;
        var stats = session.Stats!;
        Median.Text = Number(stats.Median);
        Ui.ShowScore(Score, ScoreInfo, session.Score);
        Stats.Children.Clear();
        void Add(string key, string value, string unit = "ms") => Stats.Children.Add(Ui.Row(Loc.T("reaction." + key), value, unit));
        Add("mean", Number(stats.Mean));
        Add("best", Number(stats.Best));
        Add("worst", Number(stats.Worst));
        Add("sd", Number(stats.StandardDeviation));
        Add("trials", stats.Count.ToString(Loc.CurrentCulture), "");
        Add("false", session.FalseStarts.ToString(Loc.CurrentCulture), "");
        if (session.Missed > 0) Add("missed", session.Missed.ToString(Loc.CurrentCulture), "");
        Trials.Show([.. session.Times]);
        ShowFacts(session);
    }

    private void ShowFacts(ReactionSession session)
    {
        var d = session.Display;
        // Unless every trial has a matched refresh, all of them start when Present returned, which is less exact.
        Status.Text = string.Join("     ", d.Name, string.Create(Loc.CurrentCulture, $"{d.Hertz:0.###} Hz"), Loc.T("reaction." + session.Settings.Input),
            session.FullscreenMode, $"DXGI {session.Trials.Count(t => t.RefreshQpc.HasValue)}/{session.Trials.Length}");
        Status.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
    }

    private void ShowHistory(IReadOnlyList<ReactionSession> sessions)
    {
        var rows = sessions.Select(s => new SessionRow(HistoryView.When(s.StartedUtc), s.Settings.Label, $"{s.Settings.Background} → {s.Settings.Stimulus}",
            Number(s.Stats!.Median) + " ms", s.Score.Text(Loc.CurrentCulture), s.Stats.Count.ToString(Loc.CurrentCulture), s)).ToArray();
        History.ItemsSource = rows;
        History.SelectedItem = rows.FirstOrDefault(r => r.Session.StartedUtc == _current?.StartedUtc);
        if (_current == null) Status.Text = Loc.T("reaction.empty");
    }

    private void OnSessionSelected(object sender, SelectionChangedEventArgs e)
    {
        if (History.SelectedItem is SessionRow row && row.Session.StartedUtc != _current?.StartedUtc) LoadSettings(row.Session);
    }

    // Called only on the render STA for instruction/feedback frames. No WPF surface over the test.
    private static byte[] RenderFrame(int width, int height, string title, string detail)
    {
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x16, 0x17, 0x17)), null, new Rect(0, 0, width, height));
            void Line(string text, double size, double y, Brush brush)
            {
                var line = new FormattedText(text, Loc.CurrentCulture, FlowDirection.LeftToRight,
                    new Typeface((FontFamily)Application.Current.FindResource("Ui"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), Math.Min(width * .04, height * size), brush, 1)
                { MaxTextWidth = width * .88, TextAlignment = TextAlignment.Center };
                context.DrawText(line, new Point(width * .06, height * y - line.Height / 2));
            }
            Line(title, .063, .45, Brushes.White);
            Line(detail, .028, .56, Brushes.LightGray);
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var pixels = new byte[checked(width * height * 4)];
        bitmap.CopyPixels(pixels, width * 4, 0);
        return pixels;
    }

    public void ShowPreview()
    {
        var monitor = new ReactionMonitor(new("Sample display", @"\\.\DISPLAY1", 2560, 1440, 240), 0, 0);
        Setup([monitor]);
        int[] times = [188, 204, 197, 212, 189, 183, 195, 231, 202, 193];
        var session = new ReactionSession(new(2026, 12, 30, 15, 0, 0, TimeSpan.Zero), new(Label: "Overdrive off"),
            monitor.Display, "D3D11", "Exclusive", "Windows", 1000, times.Select((ms, i) =>
                new ReactionTrial(i * 4000, 2000, i * 4000 + 2000, i * 4000 + 2003, i * 4000 + 2003 + ms, i == 4 ? 1 : 0)).ToArray());
        LoadSettings(session);
        ShowHistory([session, session with { Settings = new(Stimulus: "#00FFFF", Label: "Overdrive high"), StartedUtc = session.StartedUtc.AddMinutes(-5) }]);
    }
}
