using System.Runtime.InteropServices;

namespace WorkflowBoard;

/// <summary>
/// DPI pixel math and Win32 rounded HWND clipping for the mobile WebView2 screen.
/// SetWindowRgn takes ownership of a successful HRGN; DeleteObject only on failure.
/// </summary>
public static class NativeWindowRegion
{
    public static RoundRectParams ComputeRoundRectParams(
        double dipWidth,
        double dipHeight,
        double dipRadius,
        double dpiScaleX,
        double dpiScaleY)
    {
        var scaleX = SanitizeScale(dpiScaleX);
        var scaleY = SanitizeScale(dpiScaleY);
        var width = SanitizeDip(dipWidth);
        var height = SanitizeDip(dipHeight);
        var radius = SanitizeDip(dipRadius);

        var pxWidth = Math.Max(0, (int)Math.Round(width * scaleX));
        var pxHeight = Math.Max(0, (int)Math.Round(height * scaleY));
        var pxRadiusX = Math.Max(0, (int)Math.Round(radius * scaleX));
        var pxRadiusY = Math.Max(0, (int)Math.Round(radius * scaleY));
        return FromPixels(pxWidth, pxHeight, pxRadiusX, pxRadiusY);
    }

    public static RoundRectParams ComputeRoundRectParamsFromPixels(
        int pxWidth,
        int pxHeight,
        double dipRadius,
        double dpiScaleX,
        double dpiScaleY)
    {
        var scaleX = SanitizeScale(dpiScaleX);
        var scaleY = SanitizeScale(dpiScaleY);
        var radius = SanitizeDip(dipRadius);
        var pxRadiusX = Math.Max(0, (int)Math.Round(radius * scaleX));
        var pxRadiusY = Math.Max(0, (int)Math.Round(radius * scaleY));
        return FromPixels(Math.Max(0, pxWidth), Math.Max(0, pxHeight), pxRadiusX, pxRadiusY);
    }

    public static void ApplyRounded(
        IntPtr hwnd,
        double dipWidth,
        double dipHeight,
        double dipRadius,
        double dpiScaleX,
        double dpiScaleY)
    {
        if (hwnd == IntPtr.Zero) return;
        var p = ComputeRoundRectParams(dipWidth, dipHeight, dipRadius, dpiScaleX, dpiScaleY);
        if (p.PixelWidth <= 0 || p.PixelHeight <= 0)
        {
            Clear(hwnd);
            return;
        }

        ApplyToTree(hwnd, dipRadius, dpiScaleX, dpiScaleY, rounded: true, fallback: p);
    }

    public static void Clear(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        ApplyToTree(hwnd, 0, 1, 1, rounded: false, fallback: default);
    }

    static RoundRectParams FromPixels(int pxWidth, int pxHeight, int pxRadiusX, int pxRadiusY)
    {
        if (pxWidth <= 0) pxRadiusX = 0;
        else if (pxRadiusX * 2 > pxWidth) pxRadiusX = pxWidth / 2;
        if (pxHeight <= 0) pxRadiusY = 0;
        else if (pxRadiusY * 2 > pxHeight) pxRadiusY = pxHeight / 2;
        return new RoundRectParams(
            pxWidth,
            pxHeight,
            pxRadiusX,
            pxRadiusY,
            pxWidth + 1,
            pxHeight + 1,
            pxRadiusX * 2,
            pxRadiusY * 2);
    }

    static void ApplyToTree(
        IntPtr hwnd,
        double dipRadius,
        double dpiScaleX,
        double dpiScaleY,
        bool rounded,
        RoundRectParams fallback)
    {
        ApplyOne(hwnd, dipRadius, dpiScaleX, dpiScaleY, rounded, fallback);
        EnumWindowsProc callback = (child, _) =>
        {
            ApplyOne(child, dipRadius, dpiScaleX, dpiScaleY, rounded, fallback);
            return true;
        };
        EnumChildWindows(hwnd, callback, IntPtr.Zero);
        GC.KeepAlive(callback);
    }

    static void ApplyOne(
        IntPtr hwnd,
        double dipRadius,
        double dpiScaleX,
        double dpiScaleY,
        bool rounded,
        RoundRectParams fallback)
    {
        if (hwnd == IntPtr.Zero) return;
        if (!rounded)
        {
            SetWindowRgn(hwnd, IntPtr.Zero, true);
            return;
        }

        var p = fallback;
        if (GetClientRect(hwnd, out var rc))
        {
            var clientWidth = rc.Right - rc.Left;
            var clientHeight = rc.Bottom - rc.Top;
            if (clientWidth > 0 && clientHeight > 0)
                p = ComputeRoundRectParamsFromPixels(clientWidth, clientHeight, dipRadius, dpiScaleX, dpiScaleY);
        }
        if (p.PixelWidth <= 0 || p.PixelHeight <= 0) return;

        var hrgn = CreateRoundRectRgn(0, 0, p.Right, p.Bottom, p.EllipseWidth, p.EllipseHeight);
        if (hrgn == IntPtr.Zero) return;
        if (SetWindowRgn(hwnd, hrgn, true) == 0)
            DeleteObject(hrgn);
    }

    static double SanitizeDip(double value) =>
        double.IsNaN(value) || double.IsInfinity(value) || value < 0 ? 0 : value;

    static double SanitizeScale(double value) =>
        double.IsNaN(value) || double.IsInfinity(value) || value <= 0 ? 1 : value;

    delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetClientRect(IntPtr hWnd, out NativeRect lpRect);

    [StructLayout(LayoutKind.Sequential)]
    struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("gdi32.dll")]
    static extern IntPtr CreateRoundRectRgn(int nLeftRect, int nTopRect, int nRightRect, int nBottomRect, int nWidthEllipse, int nHeightEllipse);

    [DllImport("user32.dll")]
    static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);

    [DllImport("gdi32.dll")]
    static extern bool DeleteObject(IntPtr hObject);
}

public readonly struct RoundRectParams
{
    public RoundRectParams(
        int pixelWidth,
        int pixelHeight,
        int pixelRadiusX,
        int pixelRadiusY,
        int right,
        int bottom,
        int ellipseWidth,
        int ellipseHeight)
    {
        PixelWidth = pixelWidth;
        PixelHeight = pixelHeight;
        PixelRadiusX = pixelRadiusX;
        PixelRadiusY = pixelRadiusY;
        Right = right;
        Bottom = bottom;
        EllipseWidth = ellipseWidth;
        EllipseHeight = ellipseHeight;
    }

    public int PixelWidth { get; }
    public int PixelHeight { get; }
    public int PixelRadiusX { get; }
    public int PixelRadiusY { get; }
    public int Right { get; }
    public int Bottom { get; }
    public int EllipseWidth { get; }
    public int EllipseHeight { get; }
}
