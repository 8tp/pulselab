using System.IO;
using System.Windows;
using System.Windows.Threading;
using PulseLab.Core;
using PulseLab.Windows.System;

namespace PulseLab.App;

public partial class App : Application
{
    private Mutex? _instanceMutex;
    private bool _ownsMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Elevated helper verbs run before the single-instance guard so they can work while the app is open.
        if (e.Args.Length >= 1 && e.Args[0] is "--assign-interrupts" or "--undo-assignment" or "--device-sleep" or ElevatedMeasurement.Drivers or ElevatedMeasurement.Usb)
        {
            Environment.ExitCode = e.Args[0] switch
            {
                ElevatedMeasurement.Usb or ElevatedMeasurement.Drivers => ElevatedMeasurement.Run(e.Args),
                "--device-sleep" => DevicePowerService.RunHelper(e.Args),
                _ => AffinityService.RunHelper(e.Args),
            };
            Shutdown(Environment.ExitCode);
            return;
        }

        bool preview = e.Args.Length >= 2 && e.Args[0] == "--render-preview";
        string? logPath = preview ? Path.Combine(Path.GetTempPath(), "pulselab-preview.log") : null;
        if (!preview)
        {
            AppSettings settings = AppSettings.Load();
            Loc.SetLanguage(settings.Language);
            ThemeManager.Initialize(settings.Theme);
        }

        try
        {
            if (preview)
            {
                Log(logPath!, "OnStartup args=" + string.Join(" ", e.Args));
                Environment.ExitCode = PreviewRenderer.Run(e.Args[1..]);
                Log(logPath!, "PreviewRenderer returned " + Environment.ExitCode);
                Shutdown(Environment.ExitCode);
                return;
            }

            _instanceMutex = new Mutex(initiallyOwned: false, "Local\\PulseLab.SingleInstance");
            try
            {
                _ownsMutex = _instanceMutex.WaitOne(0);
            }
            catch (AbandonedMutexException)
            {
                _ownsMutex = true;
            }

            if (!_ownsMutex)
            {
                MessageBox.Show(Loc.T("app.pulselabIsAlreadyRunningSwitch"), "PulseLab", MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown(0);
                return;
            }

            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                if (args.ExceptionObject is Exception ex)
                {
                    AppLog.Write("PulseLab crashed", ex);
                }
            };
            TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                AppLog.Write("A background task failed", args.Exception);
                args.SetObserved();
            };

            AppLog.Write($"PulseLab starting v{typeof(App).Assembly.GetName().Version}");
            var window = new MainWindow();
            MainWindow = window;
            window.Show();
        }
        catch (Exception ex)
        {
            if (logPath != null)
            {
                Log(logPath, "EXCEPTION " + ex);
            }

            throw;
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLog.Write("An action in the window failed", e.Exception);
        e.Handled = true;
        try
        {
            MessageBox.Show(
                Loc.T("app.somethingWentWrongWithThat") + "\n" + AppLog.LogPath,
                "PulseLab",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        catch
        {
            // Nothing more we can do.
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_ownsMutex)
        {
            try
            {
                _instanceMutex?.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // Not owned any more.
            }
        }

        _instanceMutex?.Dispose();
        base.OnExit(e);
    }

    private static void Log(string path, string message)
    {
        try
        {
            File.AppendAllText(path, DateTime.Now.ToString("HH:mm:ss.fff") + " " + message + Environment.NewLine);
        }
        catch
        {
            // Diagnostics must never break startup.
        }
    }
}
