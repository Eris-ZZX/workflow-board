using System;
using System.Runtime.InteropServices;

namespace WorkflowBoard;

internal static class NativeMethods
{
    internal const int WM_DPICHANGED = 0x02E0;
    internal const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>
    /// 让系统的右键菜单 / 提示框走暗色。分层窗口（AllowsTransparency）无法叠加 DWM 模糊，
    /// 所以玻璃感由半透明底色 + 圆角 Border 实现，这里只补系统配色。
    /// </summary>
    internal static void ApplyDarkChrome(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            var on = 1;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int));
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }
}
