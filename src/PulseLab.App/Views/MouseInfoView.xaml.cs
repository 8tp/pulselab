using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using PulseLab.Core;
using PulseLab.Windows.Devices;
using PulseLab.Windows.System;

namespace PulseLab.App.Views;

public partial class MouseInfoView : UserControl
{
    private readonly MouseDeviceInfo _mouse;

    internal MouseInfoView(MouseDeviceInfo mouse)
    {
        _mouse = mouse;
        InitializeComponent();
        Loaded += RefreshClick;
    }

    private async void RefreshClick(object sender, RoutedEventArgs e)
    {
        Refresh.IsEnabled = false;
        Product.Text = Loc.T("info.title");
        Private.Text = "";
        Rows.Children.Clear();
        try
        {
            var details = await Task.Run(() => UsbMapProbe.InspectMouse(_mouse)).WaitAsync(TimeSpan.FromSeconds(8));
            Display(details, OpenMouse.Installed(true), OpenMouse.Installed(false));
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or UnauthorizedAccessException
            or System.IO.IOException or System.Runtime.InteropServices.COMException)
        {
            Rows.Children.Add(Ui.Text(Loc.T("info.unavailable"), "Dim"));
        }
        finally { Refresh.IsEnabled = true; }
    }

    internal void Display(MouseDetails d, bool desktop, bool bridge)
    {
        Product.Text = d.Product ?? Loc.T("info.title");
        Rows.Children.Clear();
        void Add(string label, string? value, string? tip = null)
        {
            var row = Ui.Row(label, value ?? "—", tip: tip, color: value == null ? "Dim" : "Text");
            row.Height = 26;
            row.ColumnDefinitions[2].Width = new GridLength(0);
            if (Rows.Children.Count > 0) Rows.Children.Add(Ui.Line());
            Rows.Children.Add(row);
        }

        Add(Loc.T("info.battery"), d.BatteryPercent is int p ? $"{p} %" : null, d.BatterySource);
        Add(Loc.T("info.connection"), d.Connection);
        Add(Loc.T("usbmap.link"), d.LinkSpeed);
        Add(Loc.T("usbmap.interrupt"), d.EndpointHz is int hz ? hz.ToString("#,0", Loc.CurrentCulture) + " Hz" : null, Loc.T("info.portTip"));
        Add("bcdDevice", d.BcdDevice);
        Add("USB REV", d.UsbRevision);
        Add("HID", d.HidVersion);
        Private.Text = $"S/N {d.Serial ?? "—"}\nContainer {d.Container?.ToString() ?? "—"}\n{_mouse.RawPath}";
        Installed.Children.Clear();
        foreach (var (name, found) in new[] { ("Desktop", desktop), ("Bridge", bridge) })
        {
            var row = Ui.Row(name, Loc.T(found ? "info.installed" : "info.absent"), color: "Dim");
            row.ColumnDefinitions[2].Width = new GridLength(0);
            Installed.Children.Add(row);
        }
    }

    private async void CheckClick(object sender, RoutedEventArgs e)
    {
        Check.IsEnabled = false;
        Bridge.Visibility = Visibility.Visible;
        Bridge.Text = "…";
        try
        {
            var rows = await OpenMouse.ReadStatus();
            Bridge.Text = rows == null ? Loc.T("info.absent") : rows.Count == 0 ? Loc.T("info.unavailable") :
                string.Join(Environment.NewLine, rows.Select(r =>
                    r.DeviceName + (r.Percent is int percent ? $", {percent} %{(r.Charging ? " ⚡" : "")}" : "") +
                    (r.Dpi is int dpi ? $", {dpi} DPI" : "") + (r.PollingRateHz is int hz ? $", {hz} Hz" : "") +
                    (r.LastSeenSecondsAgo is int age ? ", " + Loc.T("info.lastSeen", age) : "")));
        }
        finally { Check.IsEnabled = true; }
    }

    private void OpenClick(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("https://control.openmouse.app/") { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Bridge.Visibility = Visibility.Visible;
            Bridge.Text = ex.Message;
        }
    }
}
