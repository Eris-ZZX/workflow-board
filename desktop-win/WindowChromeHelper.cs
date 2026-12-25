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

    public static void ApplyMaximizedPadding(FrameworkElement? root, WindowState state)
    {
        if (root is null) return;
        root.Margin = new Thickness(0);
        if (root is Control control)
            control.Padding = state == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        else if (root is Border border)
            border.Padding = state == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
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
}
