using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PulseLab.Core;

namespace PulseLab.App.Views;

public partial class SheetView : UserControl
{
    public SheetView(TraceView view)
    {
        InitializeComponent();
        var m = view.Metrics;
        var data = view.Data.Metadata;
        var culture = Loc.CurrentCulture;
        Mouse.Text = MouseName(data);
        Route.Text = ResultText.Route(data) ?? "";
        When.Text = data.CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        Finding.Text = TraceView.Title(view.Finding, data.TargetRateHz);
        if (view.Finding.Kind != FindingKind.Clean) Finding.SetResourceReference(TextBlock.ForegroundProperty, "BadBrush");
        Product.Text = "PulseLab " + UpdateService.CurrentVersion;

        void Fact(string label, string value)
        {
            var cell = new StackPanel();
            cell.Children.Add(Ui.Text(label, "Dim", 20));
            cell.Children.Add(Ui.Text(value, size: 26));
            Setup.Children.Add(cell);
        }

        Fact(Loc.T("mouse.target"), data.TargetRateHz is double hz ? hz.ToString("#,0", culture) + " Hz" : Loc.T("mouse.autoRate"));
        Fact(Loc.T("mouse.load"), ResultText.Load(RunStore.LoadOf(data)));
        Fact(Loc.T("sheet.length"), (m.CaptureDurationMs / 1000).ToString("0.0", culture) + " s");
        Fact(Loc.T("sheet.reports"), m.ReportCount.ToString("#,0", culture));

        ResultView.Number[] rows =
        [
            new(Loc.T("score.title") + (view.Score.Status == ScoreStatus.Limited ? $" ({Loc.T("score.limited")})" : ""), view.Score.Text(culture), "/ 10", null),
            new(Loc.T("result.rate"), m.ReportRateHz.ToString("#,0", culture), "Hz", null),
            .. ResultView.Rows(view),
        ];
        foreach (var row in rows)
        {
            var line = Ui.Row(row.Label, row.Value, row.Unit, color: row.Bad ? "Bad" : "Text");
            line.Height = 54;
            line.ColumnDefinitions[2].Width = new GridLength(68);
            foreach (var text in line.Children.OfType<TextBlock>().Concat(line.Children.OfType<Panel>().SelectMany(p => p.Children.OfType<TextBlock>()))) text.FontSize = 26;
            if (Numbers.Children.Count > 0) Numbers.Children.Add(Ui.Line());
            Numbers.Children.Add(line);
        }

        Intervals.Show(view);
        Distribution.Show(view);
    }

    /// <summary>The name without the USB IDs that the picker adds after it.</summary>
    internal static string MouseName(TraceMetadata data)
    {
        string name = data.HidProduct ?? RunStore.DeviceKey(data.DeviceName);
        int ids = name.IndexOf("VID_", StringComparison.OrdinalIgnoreCase);
        name = (ids > 0 ? name[..ids] : name).TrimEnd(' ', '·', '(');
        return name.Length > 0 ? name : Loc.T("compare.unknown");
    }

    public static BitmapSource Render(TraceView view)
    {
        var sheet = new SheetView(view);
        var size = new Size(sheet.Width, sheet.Height);
        sheet.Measure(size);
        sheet.Arrange(new Rect(size));
        sheet.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(sheet);
        bitmap.Freeze();
        return bitmap;
    }

    public static void Save(BitmapSource bitmap, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
