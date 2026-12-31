using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PulseLab.App.Views;
using PulseLab.Core;

namespace PulseLab.App;

/// <summary>From Usb on, the pages are tabs of System.</summary>
internal enum AppPage { Timing, Buttons, Reaction, Runs, Usb, UsbActivity, Interrupts, Power, Try, Test }

public partial class MainWindow : Window
{
    private readonly AppSettings _settings = AppSettings.Load();
    private AppPage _page = AppPage.Timing;
    private bool _switching;
    private bool _ready;

    public MainWindow()
    {
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        BuildVersion.Text = "PulseLab " + UpdateService.CurrentVersion;
        if (!UpdateService.IsConfigured)
        {
            UpdateButton.Content = "GitHub";
            UpdateButton.ToolTip = BuildVersion.ToolTip = Loc.T("nav.updateOff");
        }
        HistoryPage.RunOpenRequested += OpenRun;
        TestPage.RunOpenRequested += OpenRun;
        MousePage.MapRequested += () => { if (!MousePage.IsBusy) ShowPage(AppPage.Usb); };
        MousePage.TryRequested += () => { if (!MousePage.IsBusy) ShowPage(AppPage.Try); };
        TryPage.PageRequested += page => ShowPage(page);
        // The Timing page records. Its full-screen window hides the change of page.
        TestPage.RunRequested += (mark, first) => { ShowPage(AppPage.Timing); MousePage.RunForTest(mark, first); };
        MousePage.TestRunEnded += () => ShowPage(AppPage.Test);
        SettingsPopup.Opened += (_, _) => SettingsButton.IsHitTestVisible = false; // or the press that closes it opens it again
        SettingsPopup.Closed += (_, _) => SettingsButton.IsHitTestVisible = true;
        Closed += (_, _) => { ReactionPage.Shutdown(); MousePage.Shutdown(); };

        foreach (var language in Loc.Languages) LanguageCombo.Items.Add(language.Name);
        LanguageCombo.SelectedIndex = Math.Max(0, Loc.Languages.ToList().FindIndex(l => l.Code == Loc.CurrentCode));
        FillThemes();
        _ready = true;
        ShowPage(AppPage.Timing);
    }

    private void OpenRun(string path)
    {
        ShowPage(AppPage.Timing);
        MousePage.OpenTrace(path);
    }

    private void FillThemes()
    {
        ThemeCombo.ItemsSource = ThemeManager.Choices.Select(id => Loc.T("theme." + id)).ToArray();
        ThemeCombo.SelectedIndex = ThemeManager.Choices.ToList().IndexOf(ThemeManager.Choice);
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e) => SettingsPopup.IsOpen = true;

    private void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || ThemeCombo.SelectedIndex < 0) return;
        string choice = ThemeManager.Choices[ThemeCombo.SelectedIndex];
        if (choice == ThemeManager.Choice) return;
        ThemeManager.Apply(choice);
        _settings.Theme = choice;
        _settings.Save();
    }

    private void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || LanguageCombo.SelectedIndex < 0) return;
        string code = Loc.Languages[LanguageCombo.SelectedIndex].Code;
        if (code == Loc.CurrentCode) return;
        Loc.SetLanguage(code);
        _settings.Language = Loc.CurrentCode;
        _settings.Save();
        LocBinder.Instance.Refresh();
        _ready = false;
        FillThemes();
        _ready = true;
        MousePage.RefreshLanguage();
        UsbMapPage.RefreshLanguage();
        ShowPage(_page);
        InvalidateTree(this);
    }

    /// <summary>Charts draw their own text, so a language change has to repaint them.</summary>
    private static void InvalidateTree(DependencyObject node)
    {
        (node as UIElement)?.InvalidateVisual();
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) InvalidateTree(VisualTreeHelper.GetChild(node, i));
    }

    /// <summary>Opens a page with fixed sample data for the offscreen preview renderer.</summary>
    internal void ShowPageForPreview(string page)
    {
        var target = page == "test-open" ? AppPage.Test : page == "usb-late" ? AppPage.UsbActivity : Enum.Parse<AppPage>(page.Replace("-", ""), ignoreCase: true);
        ShowPage(target, refresh: false);
        switch (target)
        {
            case AppPage.Reaction: ReactionPage.ShowPreview(); break;
            case AppPage.Runs: HistoryPage.ShowPreview(); break;
            case AppPage.Power: PowerPage.ShowPreview(); break;
            case AppPage.Usb: UsbMapPage.ShowPreview(PreviewRenderer.SampleUsb()); break;
            case AppPage.Interrupts: InterruptsPage.ShowPreview(); break;
            case AppPage.Try: TryPage.ShowPreview(); break;
            case AppPage.Test: TestPage.ShowPreview(unfinished: page == "test-open"); break;
        }
    }

    /// <summary>On Checked and not on Click, because Narrator and voice control select a tab without a click.</summary>
    private void OnTabChecked(object sender, RoutedEventArgs e)
    {
        if (_switching) return;
        var page = Enum.Parse<AppPage>((string)((FrameworkElement)sender).Tag);
        // One measurement at a time. Stay where it is until it ends.
        bool busy = MousePage.IsBusy || InterruptsPage.IsBusy;
        ShowPage(busy ? _page : page, refresh: !busy);
    }

    private void ShowPage(AppPage page, bool refresh = true)
    {
        _switching = true;
        _page = page;
        bool system = page >= AppPage.Usb;
        Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

        TimingTab.IsChecked = page == AppPage.Timing;
        ButtonsTab.IsChecked = page == AppPage.Buttons;
        ReactionTab.IsChecked = page == AppPage.Reaction;
        RunsTab.IsChecked = page == AppPage.Runs;
        SystemTab.IsChecked = system;
        PowerTab.IsChecked = page == AppPage.Power;
        UsbTab.IsChecked = page == AppPage.Usb;
        InterruptsTab.IsChecked = page == AppPage.Interrupts;
        TryTab.IsChecked = page == AppPage.Try;
        TestTab.IsChecked = page == AppPage.Test;
        UsbActivityTab.IsChecked = page == AppPage.UsbActivity;
        _switching = false;
        SystemTabs.Visibility = Show(system);

        if (!MousePage.IsBusy)
        {
            if (page == AppPage.Timing) MousePage.SetMode(MouseMode.Timing);
            if (page == AppPage.Buttons) MousePage.SetMode(MouseMode.Buttons);
            if (page == AppPage.UsbActivity) MousePage.SetMode(MouseMode.UsbActivity);
        }

        UIElement next = page switch
        {
            AppPage.Reaction => ReactionPage,
            AppPage.Runs => HistoryPage,
            AppPage.Usb => UsbMapPage,
            AppPage.Interrupts => InterruptsPage,
            AppPage.Power => PowerPage,
            AppPage.Try => TryPage,
            AppPage.Test => TestPage,
            _ => MousePage,
        };
        // Hide the old page first. It lets go of the mouse before the next one asks for it.
        foreach (UIElement other in new UIElement[] { MousePage, ReactionPage, HistoryPage, PowerPage, UsbMapPage, InterruptsPage, TryPage, TestPage })
            if (other != next) other.Visibility = Visibility.Collapsed;
        next.Visibility = Visibility.Visible;
        if (!refresh) return;

        switch (page)
        {
            case AppPage.Reaction: ReactionPage.Refresh(); break;
            case AppPage.Runs: HistoryPage.Refresh(); break;
            case AppPage.Power: PowerPage.Refresh(); break;
            case AppPage.Interrupts: InterruptsPage.Refresh(); break;
            case AppPage.Try: TryPage.Refresh(MousePage.RunPath); break;
            case AppPage.Test: TestPage.Refresh(MousePage.Setup); break;
        }
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (_page is not (AppPage.Timing or AppPage.Runs or AppPage.Test) || MousePage.IsBusy) return;
        if (e.Key == Key.F5 && Keyboard.Modifiers == ModifierKeys.None && _page == AppPage.Timing) MousePage.Run();
        else if (e.Key == Key.F5 && Keyboard.Modifiers == ModifierKeys.None && _page == AppPage.Test) TestPage.Record();
        else if (e.Key == Key.O && _page != AppPage.Test && Keyboard.Modifiers == ModifierKeys.Control) HistoryPage.OpenFile();
        else return;
        e.Handled = true;
    }

    private async void OnUpdateClick(object sender, RoutedEventArgs e)
    {
        if (!UpdateService.IsConfigured)
        {
            try { Process.Start(new ProcessStartInfo("https://github.com/8tp/pulselab/releases") { UseShellExecute = true }); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                UpdateStatus.Visibility = Visibility.Visible;
                UpdateStatus.Text = ex.Message;
            }
            return;
        }
        UpdateStatus.Visibility = Visibility.Visible;
        UpdateButton.IsEnabled = false;
        UpdateStatus.Text = Loc.T("update.check");
        try
        {
            UpdateCheckResult result = await UpdateService.CheckAndStageAsync();
            UpdateStatus.Text = result.Message;
            if (result.StagedZip == null || result.Version == null) return;
            var answer = MessageBox.Show(this, $"PulseLab {result.Version} · {Loc.T("update.install")}", Loc.T("nav.updateCheck"),
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;
            if (UpdateService.BeginInstall(result) is { } error) UpdateStatus.Text = error;
            else Application.Current.Shutdown();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Net.Http.HttpRequestException)
        {
            AppLog.Write("Update check", ex);
            UpdateStatus.Text = Loc.T("update.error");
        }
        finally
        {
            UpdateButton.IsEnabled = true;
        }
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        // Windows places a maximised custom-chrome window past the screen edge by its resize border.
        bool max = WindowState == WindowState.Maximized;
        Root.Margin = max ? new Thickness(SystemParameters.WindowResizeBorderThickness.Left + SystemParameters.FixedFrameVerticalBorderWidth) : default;
        MaximizeButton.Tag = max ? "M2.5,2.5 V0.5 H10.5 V8.5 H8.5 M0.5,2.5 H8.5 V10.5 H0.5 Z" : "M0.5,0.5 H10.5 V10.5 H0.5 Z";
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
