namespace WorkflowBoard;

/// <summary>
/// Opaque WebView2 canvas colors. Alpha must stay 255 so Windows 10 does not
/// take the transparent composition path that breaks click and IME input.
/// </summary>
public static class ServiceWebViewAppearance
{
    public const byte OpaqueAlpha = 255;

    public static (byte A, byte R, byte G, byte B) CanvasArgb(bool dark) =>
        dark
            ? (OpaqueAlpha, (byte)0x11, (byte)0x13, (byte)0x18)
            : (OpaqueAlpha, (byte)0xF8, (byte)0xFA, (byte)0xFD);

    public static bool IsOpaque(byte alpha) => alpha == OpaqueAlpha;
}
