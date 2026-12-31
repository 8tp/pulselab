using System.Windows;
using System.Windows.Input;

namespace PulseLab.App.Controls;

/// <summary>
/// A plot over the time of a recording. The wheel zooms at the pointer, dragging pans, double-click shows everything.
/// Plus, minus, the arrows and Home do the same from the keyboard.
/// </summary>
public abstract class ZoomPlot : Plot
{
    private const double MinSpan = 0.0005;

    private bool _dragging;
    private double _dragX, _dragStart, _dragEnd;

    /// <summary>The visible part of the recording as fractions of its length.</summary>
    public event Action<double, double>? ViewChanged;

    public bool IsZoomed => To - From < .9995;

    protected double From { get; private set; }
    protected double To { get; private set; } = 1;

    protected abstract bool HasData { get; }
    protected abstract void Hover(Point at);

    /// <summary>A click on something that can be chosen. Returns false when there is nothing.</summary>
    protected virtual bool Choose(Point at) => false;

    public void SetView(double start, double end)
    {
        double span = Math.Clamp(end - start, MinSpan, 1);
        From = Math.Clamp(start, 0, 1 - span);
        To = From + span;
        InvalidateVisual();
        ViewChanged?.Invoke(From, To);
    }

    protected double FractionAt(Point point) =>
        From + Math.Clamp((point.X - Area.Left) / Math.Max(1, Area.Width), 0, 1) * (To - From);

    private void Zoom(double at, double factor) =>
        SetView(at - (at - From) * factor, at + (To - at) * factor);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || !HasData || (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0) return;
        double span = To - From, middle = (From + To) / 2;
        switch (e.Key)
        {
            case Key.Add or Key.OemPlus: Zoom(middle, 1 / 1.5); break;
            case Key.Subtract or Key.OemMinus: Zoom(middle, 1.5); break;
            case Key.Left: SetView(From - span / 10, To - span / 10); break;
            case Key.Right: SetView(From + span / 10, To + span / 10); break;
            case Key.Home: SetView(0, 1); break;
            default: return;
        }

        e.Handled = true;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (!HasData || e.Delta == 0) return;
        Zoom(FractionAt(e.GetPosition(this)), Math.Pow(1.35, -e.Delta / 120.0));
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (!HasData || Area.IsEmpty) return;
        Focus();
        e.Handled = true;
        if (e.ClickCount == 2) { SetView(0, 1); return; }
        if (e.ClickCount == 1 && Choose(e.GetPosition(this))) return;
        _dragging = CaptureMouse();
        (_dragX, _dragStart, _dragEnd) = (e.GetPosition(this).X, From, To);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!HasData || Area.IsEmpty) return;
        if (!_dragging) { Hover(e.GetPosition(this)); return; }
        double shift = (_dragX - e.GetPosition(this).X) / Area.Width * (_dragEnd - _dragStart);
        SetView(_dragStart + shift, _dragEnd + shift);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();
    protected override void OnLostMouseCapture(MouseEventArgs e) => _dragging = false;
}
