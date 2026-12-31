using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using PulseLab.Core;
using PulseLab.Windows.System;

namespace PulseLab.App.Views;

/// <summary>Covers the screen during a run, so nothing else redraws and no click lands in another window.</summary>
public partial class RecordingWindow : Window
{
    private readonly Action _onCancel;
    private bool _finished;
    private bool _cursorHidden;

    [DllImport("user32.dll")]
    private static extern int ShowCursor(bool show);

    public RecordingWindow(Action onCancel)
    {
        InitializeComponent();
        _onCancel = onCancel;
        Loaded += (_, _) =>
        {
            if (_cursorHidden)
            {
                return;
            }

            Activate();
            Focus();
            Keyboard.Focus(this);
            nint hwnd = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(hwnd)?.AddHook(RecordingWndProc);
            CursorConfiner.ConfineToMonitor(hwnd);

            // WPF creates an invalid cursor handle on every Cursors.None update. Its handle
            // collector forces full GCs even inside a no-GC region. Balance ShowCursor once
            // per live window, including cancellation. Detached previews never hide the cursor.
            ShowCursor(false);
            _cursorHidden = true;
        };
        Closed += (_, _) =>
        {
            if (_cursorHidden)
            {
                _cursorHidden = false;
                ShowCursor(true);
                CursorConfiner.Release();
            }

            if (!_finished)
            {
                _onCancel();
            }
        };
    }

    private static nint RecordingWndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        // The session of a run turns pointer messages off. Windows still sends one now and then,
        // for example when the window opens. Nothing here reacts to the pointer, so skip WPF's work for it.
        const int WM_MOUSEMOVE = 0x0200;
        const int WM_SETCURSOR = 0x0020;
        if (msg is WM_MOUSEMOVE or WM_SETCURSOR)
        {
            handled = true;
            return msg == WM_SETCURSOR ? 1 : 0;
        }

        return 0;
    }

    /// <summary>Call before Close() when the test ended normally so the close does not count as a cancel.</summary>
    public void MarkFinished() => _finished = true;

    /// <summary>The seconds before the recording, or those that are left of it.</summary>
    public void ShowSeconds(int seconds) => SetText(RemainingText, seconds.ToString("0", Loc.CurrentCulture));

    /// <summary>Turns the countdown into the page for the recording. Call it a moment before that starts.</summary>
    public void ShowRecording(int seconds)
    {
        ShowSeconds(seconds);
        RecordingText.Visibility = Visibility.Visible;
    }

    private static void SetText(System.Windows.Controls.TextBlock block, string text)
    {
        if (!string.Equals(block.Text, text, StringComparison.Ordinal))
        {
            block.Text = text;
        }
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _onCancel();
        }
    }
}
