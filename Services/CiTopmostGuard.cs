using System;
using System.Runtime.InteropServices;

namespace LargeScreenClockRevived.Services;

public static class CiTopmostGuard
{
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;

    private static readonly IntPtr HwndTopmost = new(-1);

    public static void Arrange(IntPtr clockHwnd, IntPtr classIslandHwnd)
    {

        TrySetTopmost(clockHwnd, show: false);

        TrySetTopmost(classIslandHwnd, show: true);
    }

    private static void TrySetTopmost(IntPtr hwnd, bool show)
    {
        if (hwnd == IntPtr.Zero) return;

        try
        {
            var flags = SwpNoMove | SwpNoSize | SwpNoActivate;
            if (show) flags |= SwpShowWindow;

            SetWindowPos(hwnd, HwndTopmost, 0, 0, 0, 0, flags);
        }
        catch
        {
            // 置顶调度间隙窗口可能已关闭，句柄失效后置顶无意义。
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter,
        int x, int y, int width, int height, uint flags);
}
