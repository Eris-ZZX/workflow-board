using System;
using System.Runtime.InteropServices;

namespace WorkflowBoard;

internal static class NativeMethods
{
    internal const int WM_DPICHANGED = 0x02E0;
    internal const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    internal const uint MONITOR_DEFAULTTONEAREST = 2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    internal static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    /// <summary>
    /// Match the system title bar / menus to the current Light or DarkGlass theme.
    /// Layered windows (AllowsTransparency) cannot take DWM blur; chrome is only the system palette.
    /// </summary>
    internal static void ApplyLightChrome(IntPtr hwnd) => ApplyChrome(hwnd, dark: false);

    internal static void ApplyChrome(IntPtr hwnd, bool dark)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            var on = dark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int));
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }
}

/// <summary>物理像素矩形（Win32 口径，非 DIP）；字段由 P/Invoke 填充。</summary>
#pragma warning disable CS0649 // 由 Win32 结构体回填，编译器看不到赋值
internal struct RECT
{
    public int Left;
    public int Top;
    public int Right;
    public int Bottom;

    public int Width => Right - Left;
    public int Height => Bottom - Top;
}
#pragma warning restore CS0649

[StructLayout(LayoutKind.Sequential)]
internal struct MONITORINFO
{
    public int cbSize;
    public RECT rcMonitor;
    public RECT rcWork;
    public uint dwFlags;
}
