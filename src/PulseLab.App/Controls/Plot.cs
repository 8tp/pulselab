using System.Windows;
using System.Windows.Media;
using PulseLab.Core;

namespace PulseLab.App.Controls;

/// <summary>A range with its labelled and unlabelled ticks.</summary>
internal sealed record Axis(double Min, double Max, double[] Major, double[] Minor, bool Log = false, string Format = "#,0.###")
{
    public double At(double value) => Log ? Math.Log(value / Min) / Math.Log(Max / Min) : (value - Min) / (Max - Min);

    /// <summary>The next 1, 2 or 5 times a power of ten.</summary>
    public static double Nice(double value)
    {
        double power = Math.Pow(10, Math.Floor(Math.Log10(value)));
        double digit = value / power;
        return power * (digit <= 1.0001 ? 1 : digit <= 2.0001 ? 2 : digit <= 5.0001 ? 5 : 10);
    }

    public static Axis Linear(double min, double max, double pixels, double spacing)
    {
        double step = Nice((max - min) * spacing / Math.Max(pixels, spacing));
        double digit = step / Math.Pow(10, Math.Floor(Math.Log10(step) + 1e-9));
        int decimals = Math.Clamp((int)Math.Ceiling(-Math.Log10(step) - 1e-9), 0, 7);
        return new(min, max, Steps(min, max, step), Steps(min, max, step / (digit is > 1.5 and < 3 ? 4 : 5)),
            Format: decimals == 0 ? "#,0" : "0." + new string('0', decimals));
    }

    public static Axis Logarithmic(double min, double max, double pixels)
    {
        var major = new List<double>();
        var minor = new List<double>();
        // Label 1, 2 and 5 where they fit, otherwise whole decades.
        bool fits = pixels / Math.Log10(max / min) * Math.Log10(2) > 20;
        for (double decade = Math.Pow(10, Math.Floor(Math.Log10(min))); decade <= max; decade *= 10)
        {
            for (int i = 1; i < 10; i++)
            {
                double value = decade * i;
                if (value < min || value > max) continue;
                (i == 1 || (fits && i is 2 or 5) ? major : minor).Add(value);
            }
        }

        return new(min, max, [.. major], [.. minor], Log: true);
    }

    private static double[] Steps(double min, double max, double step)
    {
        long first = (long)Math.Ceiling(min / step - 1e-6), last = (long)Math.Floor(max / step + 1e-6);
        return [.. Enumerable.Range(0, (int)Math.Clamp(last - first + 1, 0, 2000)).Select(i => (first + i) * step)];
    }
}

/// <summary>
/// A framed plot: grid under the data, then the frame, inward ticks, labels and axis titles on top.
/// Lines are snapped to device pixels.
/// </summary>
public abstract class Plot : FrameworkElement
{
    public static readonly DependencyProperty TextSizeProperty = DependencyProperty.Register(
        nameof(TextSize), typeof(double), typeof(Plot), new FrameworkPropertyMetadata(12.0, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Typeface Face = new((FontFamily)Application.Current.FindResource("Ui"),
        FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    protected Plot()
    {
        ClipToBounds = true;
        Loaded += (_, _) => ThemeManager.ThemeChanged += InvalidateVisual;
        Unloaded += (_, _) => ThemeManager.ThemeChanged -= InvalidateVisual;
    }

    public double TextSize
    {
        get => (double)GetValue(TextSizeProperty);
        set => SetValue(TextSizeProperty, value);
    }

    /// <summary>Least room for the vertical axis at the 12 px text size, so that stacked plots line up.</summary>
    public double MinLeft { get; set; } = 44;

    private protected Axis XAxis { get; private set; } = new(0, 1, [], []);
    private protected Axis YAxis { get; private set; } = new(0, 1, [], []);

    /// <summary>The framed rectangle, valid after the first render.</summary>
    private protected Rect Area { get; private set; } = Rect.Empty;
    private protected double PixelScale { get; private set; } = 1;
    private protected double Unit => TextSize / 12;

    private protected static SolidColorBrush Ink(string token) => ThemeManager.Brush(token);

    private protected Pen Hair(string token)
    {
        var pen = new Pen(Ink(token), Math.Max(1, Math.Round(PixelScale * Unit)) / PixelScale);
        pen.Freeze();
        return pen;
    }

    private protected double Snap(double value)
    {
        double width = Math.Max(1, Math.Round(PixelScale * Unit));
        return (Math.Floor(value * PixelScale) + (width % 2 == 0 ? 0 : .5)) / PixelScale;
    }

    private protected double X(double value) => Area.Left + XAxis.At(value) * Area.Width;
    private protected double Y(double value) => Area.Bottom - YAxis.At(value) * Area.Height;

    private protected FormattedText Label(string text, string token = "Text") =>
        new(text, Loc.CurrentCulture, FlowDirection.LeftToRight, Face, TextSize, Ink(token), PixelScale);

    private protected static string Tick(double value, Axis axis) => value.ToString(axis.Format, Loc.CurrentCulture);

    /// <summary>Lays out the axes, paints the paper and grid, and clips to the frame. Returns false when there is no room.</summary>
    private protected bool Begin(DrawingContext dc, Func<double, Axis> x, Func<double, Axis> y, bool titles = true)
    {
        PixelScale = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double top = 8 * Unit, bottom = (titles ? 40 : 24) * Unit, right = 14 * Unit;
        double height = ActualHeight - top - bottom;
        if (height < 30 || ActualWidth < 120) return false;
        YAxis = y(height);
        double label = YAxis.Major.Length == 0 ? 0 : YAxis.Major.Max(v => Label(Tick(v, YAxis)).Width);
        double left = Math.Max(titles ? MinLeft : 30, label / Unit + (titles ? 27 : 9)) * Unit;
        Area = new Rect(new Point(Snap(left), Snap(top)), new Point(Snap(ActualWidth - right), Snap(top + height)));
        XAxis = x(Area.Width);

        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        dc.DrawRectangle(Ink("Plot"), null, Area);
        var grid = Hair("Grid");
        foreach (double v in XAxis.Major) dc.DrawLine(grid, new(Snap(X(v)), Area.Top), new(Snap(X(v)), Area.Bottom));
        foreach (double v in YAxis.Major) dc.DrawLine(grid, new(Area.Left, Snap(Y(v))), new(Area.Right, Snap(Y(v))));
        dc.PushClip(new RectangleGeometry(Area));
        return true;
    }

    private protected void End(DrawingContext dc, string? xTitle = null, string? yTitle = null)
    {
        dc.Pop();
        var pen = Hair("Dim");
        dc.DrawRectangle(null, pen, Area);
        void Ticks(double[] values, double length, bool vertical)
        {
            foreach (double v in values)
            {
                double at = Snap(vertical ? X(v) : Y(v));
                if (vertical)
                {
                    dc.DrawLine(pen, new(at, Area.Bottom), new(at, Area.Bottom - length));
                    dc.DrawLine(pen, new(at, Area.Top), new(at, Area.Top + length));
                }
                else
                {
                    dc.DrawLine(pen, new(Area.Left, at), new(Area.Left + length, at));
                    dc.DrawLine(pen, new(Area.Right, at), new(Area.Right - length, at));
                }
            }
        }

        Ticks(XAxis.Major, 6 * Unit, true);
        Ticks(XAxis.Minor, 3 * Unit, true);
        Ticks(YAxis.Major, 6 * Unit, false);
        Ticks(YAxis.Minor, 3 * Unit, false);

        foreach (double v in XAxis.Major)
        {
            var text = Label(Tick(v, XAxis));
            dc.DrawText(text, new(Math.Clamp(X(v) - text.Width / 2, 0, Math.Max(0, ActualWidth - text.Width)), Area.Bottom + 5 * Unit));
        }

        foreach (double v in YAxis.Major)
        {
            var text = Label(Tick(v, YAxis));
            dc.DrawText(text, new(Area.Left - 7 * Unit - text.Width, Y(v) - text.Height / 2));
        }

        if (xTitle != null)
        {
            var text = Label(xTitle, "Dim");
            dc.DrawText(text, new(Area.Left + (Area.Width - text.Width) / 2, ActualHeight - text.Height - Unit));
        }

        if (yTitle != null)
        {
            var text = Label(yTitle, "Dim");
            dc.PushTransform(new RotateTransform(-90, 0, 0));
            dc.DrawText(text, new(-(Area.Top + (Area.Height + text.Width) / 2), 0));
            dc.Pop();
        }
    }
}
