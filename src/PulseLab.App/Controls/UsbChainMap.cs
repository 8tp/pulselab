using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using PulseLab.App.Views;
using PulseLab.Core;
using PulseLab.Windows.System;

namespace PulseLab.App.Controls;

/// <summary>What to draw.</summary>
/// <param name="MouseId">The mouse in use, or null while it is not known.</param>
/// <param name="Fresh">Devices that were just plugged in.</param>
/// <param name="OfferCpuPort">Marks the free ports of controllers in the CPU.</param>
/// <param name="Enter">The page was just opened: draw the chain from the CPU outwards.</param>
public sealed record UsbPicture(IReadOnlyList<UsbChainNode> Roots, string? MouseId, IReadOnlySet<string> Fresh, bool OfferCpuPort, bool Enter);

/// <summary>
/// CPU, chipset, controllers, hubs and devices from left to right, joined by right-angled wires. While the
/// mouse moves, dots run from it to the CPU. At rest, faint dots run the other way as far as the controller,
/// which keeps asking the mouse for data. A higher poll rate puts the dots closer together.
/// </summary>
public sealed partial class UsbChainMap : Canvas
{
    private const double RowHeight = 36, BoxHeight = 28, Gap = 36, Indent = 18, CpuWidth = 74, ChipsetWidth = 112;
    private const string Mouse = "TraceBrush", Mark = "Trace2Brush", Edge = "ControlEdgeBrush";

    private enum Lane { Cpu, Chipset, Controller, Hub, Device }

    private enum Stream { Answer, Ask, Follow, Demo }

    private sealed class Box
    {
        public required string Key { get; init; }
        public required FrameworkElement Element { get; init; }
        public required Lane Lane { get; init; }
        public required int Row { get; init; }
        public int Depth { get; init; }
        public UsbChainNode? Node { get; init; }
        public Box? Parent { get; init; }
        public Path? Picture { get; init; }
        public Path? Wire { get; set; }
        public double WireLength { get; set; }
        public Rect Place { get; set; }

        /// <summary>A row for free ports, not a device.</summary>
        public bool Free { get; init; }
        public bool Offer { get; init; }
        public IEnumerable<Box> Way => Parent == null ? [this] : Parent.Way.Prepend(this);
    }

    /// <summary>The ports of a controller or hub: filled when something is plugged in, the mouse's own in its colour.</summary>
    private sealed class Sockets : FrameworkElement
    {
        private const int Most = 24;
        private readonly int _used, _free, _mouse, _columns, _rows;

        private Sockets(int used, int free, int mouse)
        {
            (_used, _free, _mouse) = (used, free, mouse);
            _rows = used + free > 4 ? 2 : 1;
            _columns = (used + free + _rows - 1) / _rows;
            Width = _columns * 7 - 2;
            Height = _rows * 8 - 2;
            Margin = new(10, 0, 0, 0);
            VerticalAlignment = VerticalAlignment.Center;
            RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);
        }

        public static Sockets? For(UsbChainNode? node, IReadOnlyList<UsbChainNode> way)
        {
            if (node is not { Kind: UsbNodeKind.Controller or UsbNodeKind.Hub, FreePorts: int free } || node.Children.Count + free is 0 or > Most) return null;
            return new(node.Children.Count, free, node.Children.Any(way.Contains) ? 0 : -1); // the mouse's way is drawn first
        }

        protected override void OnRender(DrawingContext dc)
        {
            for (int i = 0; i < _used + _free; i++)
            {
                var place = new Rect(i % _columns * 7 + .5, i / _columns * 8 + .5, 4, 5);
                if (i >= _used) dc.DrawRectangle(null, new Pen((Brush)FindResource(Edge), 1), place);
                else
                {
                    var brush = (Brush)FindResource(i == _mouse ? Mouse : "DimBrush");
                    dc.DrawRectangle(brush, new Pen(brush, 1), place);
                }
            }
        }
    }

    private readonly List<Box> _boxes = [];
    private readonly List<(WireDots Dots, Box Box, Stream Kind)> _flows = [];
    private readonly List<(Rectangle Frame, Box Box)> _fresh = [];
    private readonly List<Box> _marked = [];
    private readonly DispatcherTimer _unframe = new() { Interval = TimeSpan.FromSeconds(6) };
    private readonly DispatcherTimer _left = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private UsbPicture? _next;
    private Box? _mouse;
    private Rectangle? _die;
    private FrameworkElement? _ghost;
    private double _width = 1000;
    private bool _active;

    public UsbChainMap()
    {
        IsVisibleChanged += (_, _) => Animate();
        _unframe.Tick += (_, _) =>
        {
            _unframe.Stop();
            foreach (var (frame, _) in _fresh) Children.Remove(frame);
            _fresh.Clear();
        };
        _left.Tick += (_, _) =>
        {
            _left.Stop();
            if (_next is { } next) Build(next);
        };
    }

    private bool Moving => !Still && IsVisible && SystemParameters.ClientAreaAnimation;

    /// <summary>The preview renderer has no clock.</summary>
    internal bool Still { get; set; }

    /// <summary>Whether the mouse is sending reports right now.</summary>
    public bool Active
    {
        get => _active;
        set
        {
            if (_active == value) return;
            _active = value;
            Animate();
        }
    }

    public void Show(UsbPicture picture)
    {
        _next = picture;
        if (_left.IsEnabled) return;
        // What was unplugged leaves first. Then the rest closes the gap.
        if (Moving && !picture.Enter)
        {
            var stay = picture.Roots.SelectMany(All).Select(n => n.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var gone = _boxes.Where(b => b.Node != null && !stay.Contains(b.Node.Id)).ToList();
            if (gone.Count > 0)
            {
                Demonstrate(null);
                Follow(null);
                foreach (var box in gone)
                {
                    Slide(box.Element, 0, 30, 1, 0, 0, 260);
                    Reveal(box, 0, 200, hide: true);
                    foreach (var flow in _flows.Where(f => f.Box == box)) flow.Dots.Visibility = Visibility.Hidden;
                }

                _left.Start();
                return;
            }
        }

        Build(picture);

        static IEnumerable<UsbChainNode> All(UsbChainNode node) => node.Children.SelectMany(All).Prepend(node);
    }

    private void Build(UsbPicture picture)
    {
        var (roots, mouseId, freshIds, offerCpuPort, enter) = picture;
        var before = Moving && !enter ? _boxes.GroupBy(b => b.Key).ToDictionary(g => g.Key, g => g.First().Place) : [];
        _next = null;
        Children.Clear();
        _boxes.Clear();
        _flows.Clear();
        _fresh.Clear();
        _marked.Clear();
        (_ghost, _mouse, _die) = (null, null, null);
        var way = UsbChain.PathTo(roots, mouseId);
        int row = 0;

        // The mouse's own way comes first, so it is the straight line at the top.
        var groups = roots.GroupBy(r => r.Attach).OrderByDescending(g => way.Count > 0 && g.Contains(way[0])).ThenBy(g => g.Key switch
        {
            UsbAttach.Cpu => 0,
            UsbAttach.Chipset => 1,
            _ => 2,
        }).ToList();
        var cpu = groups.Any(g => g.Key != UsbAttach.Unknown) ? Add(Lane.Cpu, 0, "CPU", null) : null;
        foreach (var group in groups)
        {
            var parent = group.Key switch
            {
                UsbAttach.Cpu => cpu,
                UsbAttach.Chipset => Add(Lane.Chipset, row, Loc.T("usb.chipset"), cpu),
                _ => null,
            };
            foreach (var controller in group.OrderByDescending(way.Contains))
            {
                var box = Add(Lane.Controller, row, UsbChain.ShortName(controller.Name), parent, controller);
                int first = row;
                foreach (var child in controller.Children.OrderByDescending(way.Contains))
                {
                    if (child.Kind == UsbNodeKind.Hub) AddHub(child, box, 0);
                    else Add(Lane.Device, row++, child.Name, box, child);
                }

                if (controller.FreePorts > 0 || row == first && controller.FreePorts != null)
                    AddFree(controller.FreePorts.Value, row++, box, offerCpuPort && controller is { Attach: UsbAttach.Cpu, FreePorts: > 0 });
                row = Math.Max(row, first + 1);
            }
        }

        foreach (var box in _boxes.Where(b => b.Parent != null))
        {
            box.Wire = new Path { StrokeThickness = 1, IsHitTestVisible = false };
            if (box.Free) box.Wire.StrokeDashArray = [2, 3];
            RenderOptions.SetEdgeMode(box.Wire, EdgeMode.Aliased);
            box.Wire.SetResourceReference(Shape.StrokeProperty, Edge);
            Children.Insert(0, box.Wire);
        }

        _mouse = way.Count > 0 ? _boxes.FirstOrDefault(b => b.Node == way[^1]) : null;
        if (_mouse != null)
        {
            foreach (var box in _mouse.Way)
            {
                Paint(box, Mouse);
                if (box.Wire == null) continue;
                box.Wire.SetResourceReference(Shape.StrokeProperty, Mouse);
                SetZIndex(box.Wire, 1);
            }

            Flow(_mouse, Mouse, Stream.Answer);
            Flow(_mouse, Mouse, Stream.Ask);
        }

        foreach (var box in _boxes.Where(b => b.Node != null && freshIds.Contains(b.Node.Id)))
        {
            var frame = new Rectangle { StrokeThickness = 2, IsHitTestVisible = false };
            frame.SetResourceReference(Shape.StrokeProperty, Mark);
            _fresh.Add((frame, box));
            Children.Add(frame);
        }

        _unframe.Stop();
        if (_fresh.Count > 0) _unframe.Start();

        Place(_width);
        Animate();
        if (!Moving) return;
        if (enter) Enter();
        else Rearrange(before);

        void AddHub(UsbChainNode hub, Box parent, int depth)
        {
            var box = Add(Lane.Hub, row, hub.Name, parent, hub, depth);
            int first = row;
            foreach (var device in hub.Children.Where(c => c.Kind != UsbNodeKind.Hub).OrderByDescending(way.Contains)) Add(Lane.Device, row++, device.Name, box, device);
            row = Math.Max(row, first + 1);
            foreach (var next in hub.Children.Where(c => c.Kind == UsbNodeKind.Hub).OrderByDescending(way.Contains)) AddHub(next, box, depth + 1);
        }

        Box Add(Lane lane, int row, string text, Box? parent, UsbChainNode? node = null, int depth = 0)
        {
            var content = new DockPanel();
            var picture = Glyph.Draw(lane == Lane.Device ? node == way.LastOrDefault() ? nameof(UsbLook.Mouse) : node!.Look.ToString() : lane.ToString(), "DimBrush");
            var front = new Grid { Margin = new(0, 0, 7, 0) };
            front.Children.Add(picture);
            if (lane == Lane.Cpu)
            {
                _die = new Rectangle { Width = 5, Height = 5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                _die.SetResourceReference(Shape.FillProperty, "DimBrush");
                front.Children.Add(_die);
            }

            content.Children.Add(front);
            string rate = node?.PollingHz is int hz ? hz.ToString("#,0", Loc.CurrentCulture) + " Hz" : "";
            if (rate.Length > 0)
            {
                var side = Ui.Text(rate, "Dim");
                side.Margin = new(10, 0, 0, 0);
                DockPanel.SetDock(side, Dock.Right);
                content.Children.Add(side);
            }

            if (Sockets.For(node, way) is { } sockets)
            {
                DockPanel.SetDock(sockets, Dock.Right);
                content.Children.Add(sockets);
            }

            content.Children.Add(Ui.Text(text));
            var element = new Label { Style = (Style)Application.Current.FindResource("Node"), Content = content, ToolTip = Details(node) };
            var box = new Box { Key = node?.Id ?? lane.ToString(), Element = element, Lane = lane, Row = row, Depth = depth, Node = node, Parent = parent, Picture = picture };
            if (node != null) AutomationProperties.SetName(element, string.Join(", ", box.Way.Select(b => b == box ? $"{text} {rate}".Trim() : AutomationText(b))));
            else AutomationProperties.SetName(element, text);
            if (node?.Kind == UsbNodeKind.Device)
            {
                element.MouseEnter += (_, _) => Follow(box);
                element.MouseLeave += (_, _) => Follow(null);
                element.GotKeyboardFocus += (_, _) => Follow(box);
                element.LostKeyboardFocus += (_, _) => Follow(null);
            }

            _boxes.Add(box);
            Children.Add(element);
            return box;
        }

        void AddFree(int count, int row, Box parent, bool offer)
        {
            var text = Ui.Text(Loc.T("usb.free", count), offer ? "Trace2" : "Dim");
            _boxes.Add(new() { Key = parent.Key + " free", Element = text, Lane = Lane.Device, Row = row, Parent = parent, Free = true, Offer = offer });
            Children.Add(text);
        }
    }

    private static string AutomationText(Box box) => box.Node?.Name ?? AutomationProperties.GetName(box.Element);

    internal static string? Details(UsbChainNode? node)
    {
        if (node == null) return null;
        var source = node.Source;
        return string.Join("\n", new[]
        {
            node.Name,
            node.Kind == UsbNodeKind.Controller && node.Attach == UsbAttach.Unknown ? Loc.T("usb.routeUnknown") : null,
            source.LinkSpeed,
            source.PortType == null ? null : Loc.T(source.PortType == "external port" ? "usb.external" : "usb.internal"),
            source.Location,
            source.Id,
        }.Where(line => !string.IsNullOrEmpty(line)));
    }

    /// <summary>"Intel(R) USB 3.20 eXtensible Host Controller - 1.20 (Microsoft)" becomes "Intel USB 3.20".</summary>
    private static void Paint(Box box, string brush)
    {
        box.Element.SetResourceReference(Control.BorderBrushProperty, brush);
        box.Picture?.SetResourceReference(Shape.StrokeProperty, brush == Edge ? "DimBrush" : brush);
    }

    private void Follow(Box? box)
    {
        Clear(Stream.Follow);
        if (box == null || box == _mouse) return;
        Flow(box, "TextBrush", Stream.Follow);
        Draw();
        Animate();
    }

    /// <summary>Acts out a suggestion: the mouse moves to the free port, or what is in the way lights up.</summary>
    public void Demonstrate(UsbAdvice? advice)
    {
        Clear(Stream.Demo);
        foreach (var box in _marked) Paint(box, _mouse?.Way.Contains(box) == true ? Mouse : Edge);
        _marked.Clear();
        if (_ghost != null)
        {
            Children.Remove(_ghost);
            _ghost = null;
            _mouse?.Element.BeginAnimation(OpacityProperty, null);
            if (_mouse != null) _mouse.Element.Opacity = 1;
            Animate();
        }

        if (advice == null || _mouse == null) return;
        if (advice.Kind == UsbAdviceKind.CpuPort && _boxes.FirstOrDefault(b => b.Offer) is { } port)
        {
            const double Travel = 650;
            var text = new DockPanel();
            var picture = Glyph.Draw(nameof(UsbLook.Mouse), Mark);
            picture.Margin = new(0, 0, 7, 0);
            text.Children.Add(picture);
            text.Children.Add(Ui.Text(_mouse.Node!.Name));
            _ghost = new Label { Style = (Style)Application.Current.FindResource("Node"), Content = text, Width = port.Place.Width, Height = BoxHeight, IsHitTestVisible = false, Focusable = false };
            _ghost.SetResourceReference(Control.BorderBrushProperty, Mark);
            SetLeft(_ghost, port.Place.X);
            SetTop(_ghost, port.Place.Y);
            SetZIndex(_ghost, 5);
            Children.Add(_ghost);
            _mouse.Element.BeginAnimation(OpacityProperty, null);
            _mouse.Element.Opacity = .4;
            Flow(port, Mark, Stream.Demo, _mouse.Node.PollingHz);
            if (Moving)
            {
                var shift = new TranslateTransform();
                _ghost.RenderTransform = shift;
                var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
                shift.BeginAnimation(TranslateTransform.XProperty, Go(_mouse.Place.X - port.Place.X, 0, Travel, 0, ease));
                shift.BeginAnimation(TranslateTransform.YProperty, Go(_mouse.Place.Y - port.Place.Y, 0, Travel, 0, ease));
                foreach (var flow in _flows.Where(f => f.Kind == Stream.Demo))
                {
                    flow.Dots.Opacity = 0;
                    flow.Dots.BeginAnimation(OpacityProperty, Go(0, 1, 160, Travel));
                }
            }
        }
        else
        {
            foreach (var box in _boxes.Where(b => b.Node != null && advice.Nodes.Contains(b.Node)))
            {
                Paint(box, Mark);
                _marked.Add(box);
                // Everything on a shared controller meets there.
                if (advice.Kind == UsbAdviceKind.Shared) Flow(box, Mark, Stream.Demo, 500, Lane.Controller);
            }

            if (advice.Kind == UsbAdviceKind.Shared && _mouse.Way.FirstOrDefault(b => b.Lane == Lane.Controller) is { } controller)
            {
                Paint(controller, Mark);
                _marked.Add(controller);
            }
        }

        Draw();
        Animate();
    }

    private void Clear(Stream kind)
    {
        foreach (var flow in _flows.Where(f => f.Kind == kind)) Children.Remove(flow.Dots);
        _flows.RemoveAll(f => f.Kind == kind);
    }

    /// <param name="until">Stops at the box in this lane.</param>
    private void Flow(Box from, string brush, Stream kind, int? rate = null, Lane until = Lane.Cpu)
    {
        double hz = rate ?? from.Node?.PollingHz ?? 500, spacing = WireDots.Spacing(hz);
        // The controller does the asking, so nothing is asked above it.
        if (kind == Stream.Ask) until = Lane.Controller;
        foreach (var box in from.Way.Where(b => b.Wire != null && b.Lane > until))
        {
            if (_flows.Any(f => f.Box == box && f.Kind == kind)) continue;
            var dots = new WireDots(kind == Stream.Ask ? spacing * 2 : spacing, kind == Stream.Ask ? 3 : 4, brush);
            if (kind is Stream.Answer or Stream.Ask) dots.Opacity = 0; // Animate fades one of them in
            SetZIndex(dots, kind == Stream.Demo ? 3 : 2);
            Children.Add(dots);
            _flows.Add((dots, box, kind));
        }
    }

    /// <summary>Starts and stops everything that repeats, for the state the page and the mouse are in.</summary>
    private void Animate()
    {
        bool moving = Moving, active = _active || Still;
        foreach (var (dots, _, kind) in _flows)
        {
            // While the mouse is shown at another port, its present way is quiet.
            bool shown = kind switch { Stream.Answer => active && _ghost == null, Stream.Ask => !active && _ghost == null, _ => true };
            if (kind is Stream.Answer or Stream.Ask) Fade(dots, shown ? kind == Stream.Ask ? .55 : 1 : 0);
            dots.Run(!moving || !shown ? 0 : kind == Stream.Ask ? -1 : 1);
        }

        if (_mouse?.Picture is { } picture)
        {
            var turn = picture.RenderTransform as RotateTransform ?? new RotateTransform();
            picture.RenderTransform = turn;
            turn.BeginAnimation(RotateTransform.AngleProperty, moving && active ? Repeat(-9, 9, 260) : moving ? Go(turn.Angle, 0, 140) : null);
        }

        if (_die != null)
        {
            _die.SetResourceReference(Shape.FillProperty, _mouse?.Way.Contains(_boxes[0]) == true && active ? Mouse : "DimBrush");
            _die.BeginAnimation(OpacityProperty, moving && active && _mouse != null ? Repeat(1, .25, 300) : null);
        }

        void Fade(UIElement element, double to)
        {
            if (moving) element.BeginAnimation(OpacityProperty, Go(element.Opacity, to, 160));
            else
            {
                element.BeginAnimation(OpacityProperty, null);
                element.Opacity = to;
            }
        }

        static DoubleAnimation Repeat(double from, double to, double ms)
        {
            var animation = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
            Timeline.SetDesiredFrameRate(animation, 30);
            return animation;
        }
    }

    private static DoubleAnimation Go(double from, double to, double ms, double after = 0, IEasingFunction? ease = null) =>
        new(from, to, TimeSpan.FromMilliseconds(ms)) { BeginTime = TimeSpan.FromMilliseconds(after), EasingFunction = ease ?? new CubicEase { EasingMode = EasingMode.EaseOut } };

    /// <summary>The chain grows from the CPU to the devices.</summary>
    private void Enter()
    {
        var start = new Dictionary<Box, double>();
        foreach (var box in _boxes) // parents come before their children
        {
            double at = box.Parent == null ? 0 : start[box.Parent] + 100 + Math.Min((box.Row - box.Parent.Row) * 14, 160);
            start[box] = at;
            box.Element.Opacity = 0;
            box.Element.BeginAnimation(OpacityProperty, Go(0, 1, 180, at));
            Reveal(box, Math.Max(0, at - 90), 180);
        }

        // The dots start once their wires are there.
        foreach (var (dots, _, kind) in _flows)
            if (kind == Stream.Answer == _active) dots.BeginAnimation(OpacityProperty, Go(0, kind == Stream.Ask ? .55 : 1, 200, start[_mouse!] + 180));
    }

    /// <summary>New devices slide in. Everything else moves from where it was.</summary>
    private void Rearrange(Dictionary<string, Rect> before)
    {
        if (before.Count == 0) return;
        foreach (var box in _boxes)
        {
            if (_fresh.Any(f => f.Box == box))
            {
                Slide(box.Element, 30, 0, 0, 1, 180, 320);
                Reveal(box, 120, 260);
            }
            else if (before.TryGetValue(box.Key, out var old) && old.TopLeft != box.Place.TopLeft)
            {
                var shift = new TranslateTransform();
                box.Element.RenderTransform = shift;
                shift.BeginAnimation(TranslateTransform.XProperty, Go(old.X - box.Place.X, 0, 280));
                shift.BeginAnimation(TranslateTransform.YProperty, Go(old.Y - box.Place.Y, 0, 280));
                if (box.Wire == null) continue;
                box.Wire.Opacity = 0;
                box.Wire.BeginAnimation(OpacityProperty, Go(0, 1, 200, 180));
            }
        }

        foreach (var (frame, _) in _fresh)
        {
            frame.Opacity = 0;
            frame.BeginAnimation(OpacityProperty, Go(0, 1, 120, 480));
        }
    }

    private static void Slide(UIElement element, double fromX, double toX, double fromOpacity, double toOpacity, double after, double ms)
    {
        var shift = new TranslateTransform(fromX, 0);
        element.RenderTransform = shift;
        element.Opacity = fromOpacity;
        shift.BeginAnimation(TranslateTransform.XProperty, Go(fromX, toX, ms, after));
        element.BeginAnimation(OpacityProperty, Go(fromOpacity, toOpacity, ms, after));
    }

    /// <summary>Draws a wire from the parent's end, or takes it back. Dashed wires fade instead.</summary>
    private static void Reveal(Box box, double after, double ms, bool hide = false)
    {
        if (box.Wire is not { } wire) return;
        if (box.Free || box.WireLength <= 0)
        {
            wire.Opacity = hide ? 1 : 0;
            wire.BeginAnimation(OpacityProperty, Go(hide ? 1 : 0, hide ? 0 : 1, ms, after));
            return;
        }

        // One dash and one gap, each as long as the wire. The offset decides how much of the dash is on it.
        double length = box.WireLength, from = hide ? 2 * length : length, to = hide ? length : 2 * length;
        wire.StrokeDashArray = [length, length];
        wire.StrokeDashOffset = from;
        var draw = Go(from, to, ms, after);
        if (!hide)
            draw.Completed += (_, _) =>
            {
                wire.StrokeDashArray = null;
                wire.BeginAnimation(Shape.StrokeDashOffsetProperty, null);
            };
        wire.BeginAnimation(Shape.StrokeDashOffsetProperty, draw);
    }

    /// <summary>Fits the lanes into the given width. Below their smallest sizes the canvas grows wider and scrolls.</summary>
    public void Place(double width)
    {
        _width = width;
        if (_boxes.Count == 0) return;
        Demonstrate(null);
        bool hubs = _boxes.Any(b => b.Lane == Lane.Hub);
        double deepest = hubs ? _boxes.Max(b => b.Depth) * Indent : 0;
        bool chipset = _boxes.Any(b => b.Lane == Lane.Chipset);
        double left = CpuWidth + Gap, controllerAt = left + (chipset ? ChipsetWidth + Gap : 0);
        double rest = width - controllerAt - Gap - (hubs ? Gap + deepest : 0);
        double controller = Math.Clamp(rest * .26, 150, 230), hub = hubs ? Math.Clamp(rest * .28, 140, 230) + deepest : 0;
        double hubAt = controllerAt + controller + Gap, deviceAt = hubAt + (hubs ? hub + Gap : 0);
        double device = Math.Clamp(width - deviceAt, 230, 390);

        foreach (var box in _boxes)
        {
            double y = box.Row * RowHeight + (RowHeight - BoxHeight) / 2, x = box.Depth * Indent;
            box.Place = box.Lane switch
            {
                Lane.Cpu => new(0, y, CpuWidth, BoxHeight),
                Lane.Chipset => new(left, y, ChipsetWidth, BoxHeight),
                Lane.Controller => new(controllerAt, y, controller, BoxHeight),
                Lane.Hub => new(hubAt + x, y, hub - x, BoxHeight),
                _ => new(deviceAt, y, device, BoxHeight),
            };
            box.Place = new(Math.Round(box.Place.X), box.Place.Y, Math.Round(box.Place.Width), BoxHeight);
            SetLeft(box.Element, box.Place.X + (box.Free ? 9 : 0));
            SetTop(box.Element, box.Place.Y + (box.Free ? 5 : 0));
            box.Element.Width = box.Place.Width;
            if (!box.Free) box.Element.Height = BoxHeight;
        }

        foreach (var (frame, box) in _fresh)
        {
            SetLeft(frame, box.Place.X - 3);
            SetTop(frame, box.Place.Y - 3);
            (frame.Width, frame.Height) = (box.Place.Width + 6, BoxHeight + 6);
        }

        Width = Math.Round(deviceAt + device);
        Height = (_boxes.Max(b => b.Row) + 1) * RowHeight;
        Draw();
    }

    private void Draw()
    {
        foreach (var box in _boxes.Where(b => b.Wire != null)) (box.Wire!.Data, box.WireLength) = Wire(box);
        foreach (var flow in _flows) flow.Dots.Along(flow.Box.Wire!.Data, flow.Box.WireLength);
    }

    /// <summary>From a box to its parent, which is the direction its reports take.</summary>
    private static (Geometry, double) Wire(Box box)
    {
        Rect from = box.Place, to = box.Parent!.Place;
        double y = Middle(from), end = Middle(to);
        // A hub on a hub hangs below it. Everything else joins on the parent's right side.
        Point[] points = box.Lane == Lane.Hub && box.Parent.Lane == Lane.Hub
            ? [new(from.Left, y), new(to.Left + 9.5, y), new(to.Left + 9.5, to.Bottom)]
            : y == end ? [new(from.Left, y), new(to.Right, y)]
            : [new(from.Left, y), new(to.Right + Gap / 2 + .5, y), new(to.Right + Gap / 2 + .5, end), new(to.Right, end)];
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(points[0], false, false);
            context.PolyLineTo(points[1..], true, false);
        }

        geometry.Freeze();
        return (geometry, points.Zip(points.Skip(1), (a, b) => (b - a).Length).Sum());

        static double Middle(Rect r) => Math.Floor(r.Top + r.Height / 2) + .5;
    }
}
