using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace PulseLab.App.Controls;

/// <summary>Dots along a wire. Only the pen's dash offset is animated, which needs no layout and no redraw from here.</summary>
internal sealed class WireDots : FrameworkElement
{
    private static readonly DependencyProperty StrokeProperty = DependencyProperty.Register("Stroke", typeof(Brush), typeof(WireDots),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private const double Speed = 30; // px/s
    private readonly DashStyle _dashes;
    private readonly double _spacing, _size;
    private readonly bool _line;
    private Geometry? _path;
    private double _phase;
    private int _direction;

    /// <param name="line">Draws the wire too.</param>
    public WireDots(double spacing, double size, string brush, bool line = false)
    {
        _spacing = spacing;
        _size = size;
        _line = line;
        _dashes = new DashStyle([0, spacing / size], 0); // dash lengths count in stroke widths
        IsHitTestVisible = false;
        SetResourceReference(StrokeProperty, brush);
    }

    /// <summary>A higher poll rate puts the dots closer together.</summary>
    public static double Spacing(double hz) => Math.Clamp(8 * Math.Sqrt(8000 / hz), 8, 64);

    /// <summary>Puts a dot at the end of the path, so that dots from several wires meet in step.</summary>
    public void Along(Geometry path, double length)
    {
        _path = path;
        _phase = (_spacing - length % _spacing) / _size;
        Run(_direction);
        InvalidateVisual();
    }

    /// <summary>1 runs to the CPU, -1 runs to the device, 0 stands still.</summary>
    public void Run(int direction)
    {
        _direction = direction;
        _dashes.Offset = _phase;
        double period = _spacing / _size;
        var move = direction == 0 ? null : new DoubleAnimation(_phase + (direction > 0 ? period : 0), _phase + (direction > 0 ? 0 : period), TimeSpan.FromSeconds(_spacing / Speed)) { RepeatBehavior = RepeatBehavior.Forever };
        if (move != null) Timeline.SetDesiredFrameRate(move, direction > 0 ? 30 : 15); // the faint dots at rest may cost less
        _dashes.BeginAnimation(DashStyle.OffsetProperty, move);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var brush = (Brush?)GetValue(StrokeProperty);
        if (_line) dc.DrawGeometry(null, new Pen(brush, 1), _path);
        dc.DrawGeometry(null, new Pen(brush, _size) { DashStyle = _dashes, DashCap = PenLineCap.Round }, _path);
    }
}
