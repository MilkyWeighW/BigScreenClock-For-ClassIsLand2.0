using System;
using System.Runtime.InteropServices;

namespace LargeScreenClockRevived.Services;

internal static class NativeFullScreen
{
    private const uint MonitorDefaultToNearest = 2;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private static readonly IntPtr HwndTopmost = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy,
        uint flags);

    public static bool CoversMonitor(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return true;
        if (!TryGetMonitorRect(hwnd, out var monitor)) return true;
        if (!GetWindowRect(hwnd, out var window)) return true;

        return window.Left <= monitor.Left
               && window.Top <= monitor.Top
               && window.Right >= monitor.Right
               && window.Bottom >= monitor.Bottom;
    }

    public static bool ForceCoverMonitor(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;

        try
        {
            if (!TryGetMonitorRect(hwnd, out var monitor)) return false;

            return SetWindowPos(hwnd, HwndTopmost,
                monitor.Left, monitor.Top,
                monitor.Right - monitor.Left, monitor.Bottom - monitor.Top,
                SwpShowWindow | SwpNoActivate);
        }
        catch
        {
            return false;
        }
    }

    private static bool TryGetMonitorRect(IntPtr hwnd, out Rect rect)
    {
        rect = default;

        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero) return false;

        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return false;

        rect = info.Monitor;
        return true;
    }
}
