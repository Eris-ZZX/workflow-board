using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace WorkflowBoard;

/// <summary>
/// Win11 rounded corners and immersive light/dark frame. Unsupported attributes
/// on Windows 10 are ignored and never thrown to the UI.
/// </summary>
internal static class WindowChromeHelper
{
    const int DwmwaUseImmersiveDarkMode = 20;
    const int DwmwaWindowCornerPreference = 33;
    const int DwmwcpRound = 2;
    const int WmGetMinMaxInfo = 0x0024;
    const uint MonitorDefaultToNearest = 2;

    public static void Apply(Window window)
    {
        if (window is null) return;
        Apply(new WindowInteropHelper(window).Handle, ThemeManager.IsDark);
    }

    public static void Apply(IntPtr hwnd, bool dark)
    {
        if (hwnd == IntPtr.Zero) return;
        TrySet(hwnd, DwmwaUseImmersiveDarkMode, dark ? 1 : 0);
        TrySet(hwnd, DwmwaWindowCornerPreference, DwmwcpRound);
    }

    public static void AttachWorkAreaMaximize(Window window)
    {
        if (window is null) return;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
    }

    public static void ApplyMaximizedPadding(FrameworkElement? root, WindowState state)
    {
        if (root is null) return;
        root.Margin = new Thickness(0);
        // WindowChrome still reserves an invisible resize border when maximized.
        // 7px matches ResizeBorderThickness 6 + GlassFrameThickness 1 so caption
        // buttons stay inside the work area without a large empty frame.
        var pad = state == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        if (root is Control control)
            control.Padding = pad;
        else if (root is Border border)
            border.Padding = pad;
    }

    static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WmGetMinMaxInfo) return IntPtr.Zero;
        ApplyWorkAreaMinMax(hwnd, lParam);
        handled = true;
        return IntPtr.Zero;
    }

    static void ApplyWorkAreaMinMax(IntPtr hwnd, IntPtr lParam)
    {
        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero) return;

        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref info)) return;

        var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
        var work = info.rcWork;
        var screen = info.rcMonitor;

        // WM_GETMINMAXINFO uses Win32 physical pixels, including multi-monitor offsets.
        mmi.ptMaxPosition.X = work.Left - screen.Left;
        mmi.ptMaxPosition.Y = work.Top - screen.Top;
        mmi.ptMaxSize.X = Math.Max(1, work.Right - work.Left);
        mmi.ptMaxSize.Y = Math.Max(1, work.Bottom - work.Top);
        mmi.ptMaxTrackSize.X = mmi.ptMaxSize.X;
        mmi.ptMaxTrackSize.Y = mmi.ptMaxSize.Y;

        if (mmi.ptMinTrackSize.X <= 0 || mmi.ptMinTrackSize.Y <= 0)
        {
            var dpi = GetDpiForWindowSafe(hwnd);
            var window = HwndSource.FromHwnd(hwnd)?.RootVisual as Window;
            var minWidth = window?.MinWidth > 0 ? window.MinWidth : 0;
            var minHeight = window?.MinHeight > 0 ? window.MinHeight : 0;
            if (minWidth > 0) mmi.ptMinTrackSize.X = (int)Math.Ceiling(minWidth * dpi / 96.0);
            if (minHeight > 0) mmi.ptMinTrackSize.Y = (int)Math.Ceiling(minHeight * dpi / 96.0);
        }

        Marshal.StructureToPtr(mmi, lParam, true);
    }

    static uint GetDpiForWindowSafe(IntPtr hwnd)
    {
        try
        {
            var dpi = GetDpiForWindow(hwnd);
            return dpi == 0 ? 96u : dpi;
        }
        catch (EntryPointNotFoundException)
        {
            return 96;
        }
    }

    static void TrySet(IntPtr hwnd, int attribute, int value)
    {
        try
        {
            _ = DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int));
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [DllImport("user32.dll")]
    static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    static extern uint GetDpiForWindow(IntPtr hwnd);

    [StructLayout(LayoutKind.Sequential)]
    struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }
}
