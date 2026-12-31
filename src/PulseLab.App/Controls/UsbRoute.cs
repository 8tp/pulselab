using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using PulseLab.App.Views;
using PulseLab.Core;
using PulseLab.Windows.System;

namespace PulseLab.App.Controls;

/// <summary>
/// The way of one mouse from the CPU, on one line: a box for each stop, then the mouse picker, which is the
/// child set in XAML. Where there is no room, names give way to their pictures.
/// </summary>
public sealed class UsbRoute : Panel
{
    private const double Gap = 24, BoxHeight = 28, SmallBox = 32, PickerMin = 150;

    /// <param name="Keep">Lower ones lose their name first.</param>
    private sealed record Stop(Button Box, int Keep);

    private readonly List<Stop> _stops = [];
    private readonly DispatcherTimer _rest = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private WireDots? _dots;
    private bool _moving;

    public UsbRoute()
    {
        _rest.Tick += (_, _) => { _rest.Stop(); Run(false); };
        IsVisibleChanged += (_, _) => Run(false);
    }

    /// <summary>A box was pressed.</summary>
    public event Action? MapRequested;

    private UIElement? Picker => InternalChildren.Cast<UIElement>().FirstOrDefault(c => c != _dots && _stops.All(s => s.Box != c));

    /// <summary>Shows the way from the controller to the mouse. An empty way leaves only the picker.</summary>
    public void Show(IReadOnlyList<UsbChainNode> way, int? pollingHz)
    {
        foreach (var stop in _stops) Children.Remove(stop.Box);
        if (_dots != null) Children.Remove(_dots);
        _stops.Clear();
        _dots = null;
        if (way.Count > 0)
        {
            if (way[0].Attach != UsbAttach.Unknown) Add("Cpu", "CPU", null, 0);
            if (way[0].Attach == UsbAttach.Chipset) Add("Chipset", Loc.T("usb.chipset"), null, 0);
            foreach (var node in way.Take(way.Count - 1))
            {
                if (node.Kind == UsbNodeKind.Controller) Add("Controller", UsbChain.ShortName(node.Name), node, 1);
                else Add("Hub", node.Name, node, 2);
            }

            _dots = new WireDots(Math.Min(WireDots.Spacing(pollingHz ?? 500), Gap / 2), 4, "TraceBrush", line: true);
            Children.Insert(0, _dots);
        }

        (Picker as Control)?.SetResourceReference(Control.BorderBrushProperty, way.Count > 0 ? "TraceBrush" : "ControlEdgeBrush");
        InvalidateMeasure();
    }

    /// <summary>Reports are arriving from this mouse. Its dots run until it rests.</summary>
    public void Pulse()
    {
        if (!_moving) Run(true);
        _rest.Stop();
        _rest.Start();
    }

    /// <summary>Stands still at once, so that nothing is drawn while a run is recorded.</summary>
    public void Rest()
    {
        _rest.Stop();
        Run(false);
    }

    private void Run(bool moving)
    {
        _moving = moving && IsVisible && SystemParameters.ClientAreaAnimation;
        _dots?.Run(_moving ? 1 : 0);
    }

    private void Add(string picture, string name, UsbChainNode? node, int keep)
    {
        var content = new DockPanel();
        var glyph = Glyph.Draw(picture, "TraceBrush");
        glyph.Margin = new(0, 0, 6, 0);
        content.Children.Add(glyph);
        var text = Ui.Text(name);
        text.TextTrimming = TextTrimming.None;
        text.Margin = new(0, 0, 3, 0);
        content.Children.Add(text);
        var details = UsbChainMap.Details(node);
        var box = new Button
        {
            Style = (Style)Application.Current.FindResource("Stop"),
            Content = content,
            ToolTip = (details ?? name) + "\n\n" + Loc.T("usb.openMap"),
        };
        AutomationProperties.SetName(box, name);
        AutomationProperties.SetHelpText(box, Loc.T("usb.openMap"));
        box.Click += (_, _) => MapRequested?.Invoke();
        _stops.Add(new(box, keep));
        Children.Insert(_stops.Count - 1, box); // before the picker, so the keyboard goes from left to right
    }

    protected override Size MeasureOverride(Size available)
    {
        var open = new Size(double.PositiveInfinity, BoxHeight);
        double picker = 0, stops = 0;
        if (Picker is { } child)
        {
            child.Measure(open);
            picker = Math.Ceiling(child.DesiredSize.Width);
        }

        for (int level = 0; level <= 3; level++)
        {
            stops = _stops.Count * Gap;
            foreach (var stop in _stops)
            {
                stop.Box.Width = stop.Keep < level ? SmallBox : double.NaN;
                stop.Box.Measure(open);
                stops += Math.Ceiling(stop.Box.DesiredSize.Width);
            }

            if (stops + picker <= available.Width) break;
        }

        if (stops + picker > available.Width)
        {
            picker = Math.Max(PickerMin, available.Width - stops);
            Picker?.Measure(new(picker, BoxHeight));
        }

        _dots?.Measure(new(stops + picker, BoxHeight));
        return new(Math.Min(stops + picker, available.Width), BoxHeight);
    }

    protected override Size ArrangeOverride(Size final)
    {
        double x = 0;
        double y = Math.Floor(BoxHeight / 2) + .5;
        var wires = new StreamGeometry();
        using (var context = wires.Open())
        {
            foreach (var stop in _stops)
            {
                double width = Math.Ceiling(stop.Box.DesiredSize.Width);
                stop.Box.Arrange(new(x, 0, width, BoxHeight));
                x += width;
                // From the mouse to the CPU, which is the direction its reports take.
                context.BeginFigure(new(x + Gap, y), false, false);
                context.LineTo(new(x, y), true, false);
                x += Gap;
            }
        }

        wires.Freeze();
        Picker?.Arrange(new(x, 0, Math.Max(0, Math.Min(Math.Ceiling(Picker.DesiredSize.Width), final.Width - x)), BoxHeight));
        if (_dots != null)
        {
            _dots.Arrange(new(0, 0, final.Width, BoxHeight));
            _dots.Along(wires, Gap);
        }

        return final;
    }
}
