using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace PulseLab.App.Controls;

/// <summary>Line pictures for the USB chain, drawn on an 18 px grid.</summary>
internal static class Glyph
{
    public const double Size = 18;

    private static readonly Dictionary<string, string> Data = new()
    {
        ["Cpu"] = "M4.5 4.5H13.5V13.5H4.5Z M6.5 4.5V2 M9 4.5V2 M11.5 4.5V2 M6.5 16V13.5 M9 16V13.5 M11.5 16V13.5 M4.5 6.5H2 M4.5 9H2 M4.5 11.5H2 M16 6.5H13.5 M16 9H13.5 M16 11.5H13.5",
        ["Chipset"] = "M4.5 2.5H13.5V15.5H4.5Z M4.5 5.5H2 M4.5 9H2 M4.5 12.5H2 M16 5.5H13.5 M16 9H13.5 M16 12.5H13.5 M7 5H8",
        ["Controller"] = "M1.5 5.5H16.5V12.5H1.5Z M4 8.5H14V10.5H4Z",
        ["Hub"] = "M2 6.5H6.5V11.5H2Z M6.5 9H11.5 M11.5 3.5H9V14.5H11.5 M11.5 2H15.5V5H11.5Z M11.5 7.5H15.5V10.5H11.5Z M11.5 13H15.5V16H11.5Z",
        ["Mouse"] = "M9 1.5C5.9 1.5 4.7 3.9 4.7 7V11.2C4.7 14.4 6.4 16.5 9 16.5S13.3 14.4 13.3 11.2V7C13.3 3.9 12.1 1.5 9 1.5Z M9 4.3V7.2",
        ["Keyboard"] = "M1.5 5H16.5V13.5H1.5Z M4 7.7H5 M7 7.7H8 M10 7.7H11 M13 7.7H14 M5.5 10.8H12.5",
        ["Audio"] = "M2.5 7.5V10.5 M5.75 5V13 M9 2V16 M12.25 5.5V12.5 M15.5 7.5V10.5",
        ["Camera"] = "M9 2A5.2 5.2 0 1 1 9 12.4A5.2 5.2 0 1 1 9 2Z M9 5.4A1.8 1.8 0 1 1 9 9A1.8 1.8 0 1 1 9 5.4Z M9 12.4V15.5 M5 15.5H13",
        ["Storage"] = "M1.5 5.5H11.5V12.5H1.5Z M11.5 7H16.5V11H11.5 M4 9H6",
        ["Key"] = "M5.5 5.5A3.5 3.5 0 1 1 5.5 12.5A3.5 3.5 0 1 1 5.5 5.5Z M9 9H16.5V12 M13.5 9V11.5",
        ["Radio"] = "M9 14.4V14.6 M6 11.2A4.4 4.4 0 0 1 12 11.2 M3.6 8.4A8 8 0 0 1 14.4 8.4 M1.4 5.6A11.4 11.4 0 0 1 16.6 5.6",
        ["Gamepad"] = "M5.5 4.5H12.5C15 4.5 16.2 8.5 16.5 11.6C16.7 14 14.2 14.4 13.2 12.8L12 11H6L4.8 12.8C3.8 14.4 1.3 14 1.5 11.6C1.8 8.5 3 4.5 5.5 4.5Z M4.8 7.8H7.4 M6.1 6.5V9.1 M11.7 7.8H12.2",
        ["Printer"] = "M5 6.5V2.5H13V6.5 M5 12.5H2V6.5H16V12.5H13 M5 10.5H13V15.5H5Z",
        ["Other"] = "M7 8V2.5H11V8 M5.5 8H12.5V12A1.5 1.5 0 0 1 11 13.5H7A1.5 1.5 0 0 1 5.5 12Z M9 13.5V16.5",
    };

    private static readonly Dictionary<string, Geometry> Shapes = [];

    public static Path Draw(string name, string brush)
    {
        if (!Shapes.TryGetValue(name, out var shape))
        {
            shape = Geometry.Parse(Data[name]);
            shape.Freeze();
            Shapes[name] = shape;
        }

        var path = new Path
        {
            Data = shape,
            Width = Size,
            Height = Size,
            StrokeThickness = 1.2,
            StrokeStartLineCap = PenLineCap.Square,
            StrokeEndLineCap = PenLineCap.Square,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new(.5, .5),
        };
        path.SetResourceReference(Shape.StrokeProperty, brush);
        return path;
    }
}
