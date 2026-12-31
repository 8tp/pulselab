using System.Windows;
using System.Windows.Controls;
using PulseLab.Core;
using PulseLab.Windows.System;

namespace PulseLab.App.Views;

/// <summary>Power-saving settings that can put a USB device to sleep. Every change is backed up first and can be restored.</summary>
public partial class PowerView : UserControl
{
    private static readonly double[] Widths = [0, 140, 190, 140];

    private readonly PowerService _service = new();
    private List<string> _saved = [];
    private int _turn;

    public PowerView() => InitializeComponent();

    public async void Refresh()
    {
        DevicesInfo.ToolTip = Loc.T("powerTip.controlsTheWindowsAllowThe") + "\n\n" + Loc.T("power.admin");
        SettingsPanel.Children.Clear();
        RestoreAllButton.IsEnabled = false;
        FooterText.Text = MouseView.Short(_service.BackupPath);
        FooterText.ToolTip = _service.BackupPath;
        try
        {
            _saved = DevicePowerService.Saved();
            RestoreAllButton.IsEnabled = _saved.Count != 0 || _service.HasBackups;
            var settings = _service.ReadAll();
            ShowPlan(PowerService.GetPlanName(PowerService.GetActiveScheme()), PowerService.IsOnAc(), settings);
        }
        catch (Exception ex)
        {
            FooterText.Text = Loc.T("power.failed") + " " + ex.Message;
            DevicesPanel.Children.Clear();
            return;
        }

        // Asking Windows for the devices takes a second or more. The old rows stay until then, but cannot be pressed.
        int turn = ++_turn;
        DevicesPanel.IsEnabled = false;
        if (DevicesPanel.Children.Count == 0) DevicesPanel.Children.Add(Ui.Text(Loc.T("power.reading"), "Dim"));
        IReadOnlyList<DevicePowerInfo> devices = [];
        string? problem = null;
        try
        {
            devices = await Task.Run(DevicePowerService.List);
        }
        catch (Exception ex)
        {
            problem = ex.Message;
        }

        if (turn != _turn) return;
        DevicesPanel.IsEnabled = true;
        DevicesPanel.Children.Clear();
        if (problem == null) ShowDevices(devices);
        else DevicesPanel.Children.Add(Ui.Text(problem, "Bad", wrap: true));
    }

    /// <summary>Changes something away from the window's thread, because Windows may first ask for permission. Then it says how that went.</summary>
    private async Task Change(Func<string?> change)
    {
        Body.IsEnabled = false;
        string? said;
        try
        {
            said = await Task.Run(change);
        }
        catch (Exception ex)
        {
            AppLog.Write("Power settings", ex);
            said = Loc.T("power.failed") + " " + ex.Message;
        }

        Body.IsEnabled = true;
        Refresh();
        if (said != null) FooterText.Text = said;
    }

    internal void ShowPreview()
    {
        DevicesInfo.ToolTip = "";
        ShowPlan("Balanced", true, Sample());
        ShowDevices([new("a", "USB Root Hub (USB 3.0)", true), new("b", "Sample mouse A", false), new("c", "Sample keyboard", true)]);
        FooterText.Text = Loc.T("timing.preview");
    }

    internal static IReadOnlyList<PowerSettingStatus> Sample()
    {
        PowerSettingStatus Row(string name, string unit, uint value, uint off, string text, bool backup = false) =>
            new(default, default, name, name, unit, value, value, off, true, value == off, backup, text, default);
        return
        [
            Row("USB selective suspend", "", 1, 0, "On"), Row("USB 3 link power management", "", 0, 0, "Off", backup: true),
            Row("PCI Express link state power management", "", 1, 0, "Moderate"), Row("Minimum processor state", "percent", 5, 50, "5%"),
            Row("Processor core parking minimum", "percent", 100, 100, "100%"),
        ];
    }

    private void ShowPlan(string plan, bool onAc, IReadOnlyList<PowerSettingStatus> settings)
    {
        PlanText.Text = $"{plan}, {Loc.T(onAc ? "power.ac" : "power.battery")}" + (settings.Count < 5 ? ". " + Loc.T("power.unreadable") : "");
        foreach (var status in settings)
        {
            string action = status.Unit == "percent" ? Loc.T("system.set", status.OffValue) : Loc.T("system.off");
            AddRow(SettingsPanel, SettingName(status), status.Description, Current(status),
                Done(status) ? null : Ui.Button(action, (_, _) => Apply(status, off: true)),
                status.HasBackup ? Ui.Button(Loc.T("system.restore"), (_, _) => Apply(status, off: false)) : null);
        }
    }

    private void ShowDevices(IReadOnlyList<DevicePowerInfo> devices)
    {
        if (devices.Count == 0) DevicesPanel.Children.Add(Ui.Text(Loc.T("power.empty"), "Dim"));
        foreach (var device in devices)
        {
            bool pending = _saved.Contains(device.InstanceName, StringComparer.OrdinalIgnoreCase);
            AddRow(DevicesPanel, device.Name, null, Loc.T(device.AllowPowerOff ? "system.allowed" : "system.stay"),
                device.AllowPowerOff && !pending ? Ui.Button(Loc.T("system.deny"), (_, _) => ToggleDevice(device, allow: false)) : null,
                pending ? Ui.Button(Loc.T("system.restore"), (_, _) => ToggleDevice(device, allow: true)) : null, device.InstanceName);
        }
    }

    private static void AddRow(Panel panel, string name, string? tip, string value, Button? change, Button? restore, string? hover = null)
    {
        var label = new DockPanel { LastChildFill = false };
        var text = Ui.Text(name);
        text.ToolTip = hover;
        label.Children.Add(text);
        if (tip != null) label.Children.Add(Ui.Info(tip));
        foreach (var button in new[] { change, restore })
        {
            if (button != null) button.HorizontalAlignment = HorizontalAlignment.Left;
        }

        var row = Ui.Cells(Widths, label, Ui.Text(value), change, restore);
        row.Height = 32;
        panel.Children.Add(Ui.Line());
        panel.Children.Add(row);
    }

    private async void ToggleDevice(DevicePowerInfo device, bool allow) => await Change(() =>
        DevicePowerService.Change(device.InstanceName, allow) switch
        {
            HelperReply<string>.Cancelled => null,
            0 => Said(true, device.Name),
            DevicePowerService.NoOriginal => $"{device.Name}: {Loc.T("power.noOriginal")}",
            int code => Said(false, $"{device.Name} ({code})"),
        });

    private static string Said(bool worked, string name) => worked ? $"{Loc.T("power.verified")}: {name}" : $"{Loc.T("power.failed")} {name}";

    /// <summary>A percentage already at or above the suggested floor has nothing to gain.</summary>
    internal static bool Done(PowerSettingStatus status) =>
        status.IsOff || (status.Unit == "percent" && (status.OnAc ? status.AcValue : status.DcValue) >= status.OffValue);

    internal static string Current(PowerSettingStatus status) =>
        "power." + status.CurrentText.ToLowerInvariant() is var key && Loc.HasKey(key) ? Loc.T(key) : status.CurrentText;

    internal static string SettingName(PowerSettingStatus status) => status.Name switch
    {
        "USB selective suspend" => Loc.T("power.suspend"),
        "USB 3 link power management" => Loc.T("power.link"),
        "PCI Express link state power management" => Loc.T("power.pcie"),
        "Minimum processor state" => Loc.T("power.cpu"),
        "Processor core parking minimum" => Loc.T("power.parking"),
        _ => status.Name,
    };

    private async void Apply(PowerSettingStatus status, bool off) => await Change(() =>
        Said(off ? _service.ApplyOff(status) : _service.Restore(status), SettingName(status)));

    private async void OnRestoreAllClick(object sender, RoutedEventArgs e) => await Change(() =>
    {
        // Check both files before restoring any plan values.
        var devices = DevicePowerService.Saved();
        var (restored, failed) = _service.RestoreAll();
        bool unknown = false;
        foreach (string instance in devices)
        {
            try
            {
                int code = DevicePowerService.Change(instance, true);
                if (code == 0) restored++;
                else if (code == DevicePowerService.NoOriginal) unknown = true;
                else failed++;
            }
            catch (Exception ex) { AppLog.Write("Device restore", ex); failed++; }
        }

        string said = Loc.T("power.restored", restored, failed);
        return unknown ? said + " " + Loc.T("power.noOriginal") : said;
    });

    private void OnRefreshClick(object sender, RoutedEventArgs e) => Refresh();
}
