using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using PulseLab.Core;
using PulseLab.Windows.System;

namespace PulseLab.App.Views;

/// <summary>The USB devices of this PC, the mouse's way to the CPU, and what could be tried about it.</summary>
public partial class UsbMapView : UserControl
{
    private readonly UsbWatch _usb = new();
    private readonly DispatcherTimer _rest = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private HashSet<string>? _known;

    public UsbMapView()
    {
        InitializeComponent();
        _usb.Changed += Show;
        _usb.Moving += _ =>
        {
            Map.Active = true;
            _rest.Stop();
            _rest.Start();
        };
        _rest.Tick += (_, _) => { _rest.Stop(); Map.Active = false; };
        IsVisibleChanged += (_, _) =>
        {
            _known = null; // only changes seen while the page is open are news
            if (IsVisible && !Map.Still) Map.Opacity = 0; // the last picture may be out of date
            if (IsVisible) _usb.Start(this);
            else _usb.Stop();
        };
    }

    public void RefreshLanguage()
    {
        if (_usb.Now != null) Show();
    }

    private void Show()
    {
        Map.Opacity = 1;
        var chain = _usb.Now?.Roots ?? [];
        string? mouse = _usb.Mouse?.Node;
        var way = UsbChain.PathTo(chain, mouse);
        var advice = UsbChain.Advise(chain, mouse);
        var devices = chain.SelectMany(UsbChain.Devices).Select(d => d.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool first = _known == null;
        var fresh = devices.Where(id => _known?.Contains(id) == false).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _known = devices;

        MouseName.Text = way.Count > 0 ? way[^1].Name : Loc.T("usbmap.title");
        AdvicePanel.Children.Clear();
        if (chain.Count == 0) AdvicePanel.Children.Add(Ui.Text(Loc.T("usbmap.noUsbControllersWereFound"), "Dim"));
        else if (way.Count == 0) AdvicePanel.Children.Add(Ui.Text(Loc.T(_usb.Mouse != null ? "usb.notUsb" : "usb.find"), "Dim"));
        foreach (var item in advice)
        {
            var (title, tip) = Words(item);
            // Pointing at a suggestion acts it out in the picture.
            var line = new DockPanel { Height = 26, LastChildFill = false, HorizontalAlignment = HorizontalAlignment.Left, Background = Brushes.Transparent };
            var text = Ui.Text(title);
            line.Children.Add(text);
            line.Children.Add(Ui.Info(tip));
            void Demonstrate(bool on)
            {
                bool acts = on && item.Kind != UsbAdviceKind.Good;
                text.SetResourceReference(TextBlock.ForegroundProperty, acts ? "Trace2Brush" : "TextBrush");
                Map.Demonstrate(acts ? item : null);
            }

            line.MouseEnter += (_, _) => Demonstrate(true);
            line.MouseLeave += (_, _) => Demonstrate(false);
            line.IsKeyboardFocusWithinChanged += (_, e) => Demonstrate((bool)e.NewValue);
            AdvicePanel.Children.Add(line);
        }

        Map.Show(new(chain, mouse, fresh, advice.Any(a => a.Kind == UsbAdviceKind.CpuPort), Enter: first));
    }

    internal static (string Title, string Tip) Words(UsbAdvice advice) => advice.Kind switch
    {
        UsbAdviceKind.Hub => (Loc.T("usb.hub", advice.About), Loc.T("usb.hubTip")),
        UsbAdviceKind.CpuPort => (Loc.T("usb.cpuPort"), Loc.T("usb.cpuPortTip")),
        UsbAdviceKind.CpuPortBusy => (Loc.T("usb.cpuBusy", advice.About), Loc.T("usb.cpuBusyTip")),
        UsbAdviceKind.Shared => (Loc.T("usb.shared", advice.About), Loc.T("usb.sharedTip")),
        _ => (Loc.T("usb.good"), Loc.T("usb.goodTip")),
    };

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => Map.Place(Math.Min(1200, e.NewSize.Width - 32 - SystemParameters.VerticalScrollBarWidth));

    private void OnRefreshClick(object sender, RoutedEventArgs e) => _usb.Refresh();

    internal void ShowPreview(UsbNow usb)
    {
        Map.Still = true;
        _usb.ShowPreview(usb, usb.Mice[0]);
    }

    /// <summary>The picture while the suggestion about a free port is pointed at.</summary>
    internal void DemonstrateForPreview() => Map.Demonstrate(UsbChain.Advise(_usb.Now!.Roots, _usb.Mouse!.Node).First(a => a.Kind == UsbAdviceKind.CpuPort));
}
