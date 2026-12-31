using System.Runtime.InteropServices;

namespace PulseLab.Windows.System;

/// <summary>Confines the pointer to the monitor that holds a window, so circling can never leak onto a second display.</summary>
public static class CursorConfiner
{
    private const uint MonitorDefaultToNearest = 2;

    public static bool ConfineToMonitor(nint hwnd)
    {
        try
        {
            nint monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
            if (monitor == 0)
            {
                return false;
            }

            var info = new MONITORINFO { CbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfoW(monitor, ref info))
            {
                return false;
            }

            RECT rect = info.RcMonitor;
            return ClipCursorRect(ref rect);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    public static void Release()
    {
        try
        {
            ClipCursor(0);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Nothing to release.
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public uint CbSize;
        public RECT RcMonitor;
        public RECT RcWork;
        public uint DwFlags;
    }

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(nint monitor, ref MONITORINFO info);

    [DllImport("user32.dll", EntryPoint = "ClipCursor", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClipCursorRect(ref RECT rect);

    [DllImport("user32.dll", EntryPoint = "ClipCursor", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClipCursor(nint rect);
}
