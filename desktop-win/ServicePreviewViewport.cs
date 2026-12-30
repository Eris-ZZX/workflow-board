namespace WorkflowBoard;

/// <summary>
/// Pure layout math for the embedded service preview: desktop fill versus a
/// centered phone viewport. The inner screen stays 390×844; WebView2 height
/// subtracts the 18px top and bottom safe areas so CDP metrics match the
/// rectangular page surface.
/// </summary>
public static class ServicePreviewViewport
{
    public const double MobileWidth = 390;
    public const double MobileMaxHeight = 844;
    public const double MobileInset = 12;
    public const double MobileFrameBorder = 1;
    public const double MobileBezel = 3;
    public const double MobilePadding = MobileBezel;
    public const double MobilePaddingX = MobilePadding;
    public const double MobilePaddingY = MobilePadding;
    public const double MobileInnerBorder = 1;
    public const double ScreenCornerRadius = 18;
    public const double MobileInnerCornerRadius = 19;
    public const double MobileBezelInnerRadius = 22;
    public const double MobileCornerRadius = 23;
    public const double SafeAreaHeight = 18;
    public const double SafeAreaTotal = SafeAreaHeight * 2;

    public static double ChromePerSide => MobileFrameBorder + MobileBezel + MobileInnerBorder;
    public static double ChromeX => ChromePerSide * 2;
    public static double ChromeY => ChromePerSide * 2;

    public static ServicePreviewViewportLayout Compute(bool mobile, double containerWidth, double containerHeight)
    {
        var width = Sanitize(containerWidth);
        var height = Sanitize(containerHeight);
        if (!mobile)
        {
            return new ServicePreviewViewportLayout(
                stretch: true,
                showFrame: false,
                frameWidth: width,
                frameHeight: height,
                screenWidth: width,
                screenHeight: height,
                contentWidth: width,
                contentHeight: height,
                safeAreaHeight: 0);
        }

        var availableWidth = Math.Max(0, width - MobileInset * 2);
        var availableHeight = Math.Max(0, height - MobileInset * 2);
        var maxFrameWidth = MobileWidth + ChromeX;
        var maxFrameHeight = MobileMaxHeight + ChromeY;
        var frameWidth = availableWidth <= 0 ? 0 : Math.Min(maxFrameWidth, availableWidth);
        var frameHeight = availableHeight <= 0 ? 0 : Math.Min(maxFrameHeight, availableHeight);
        var screenWidth = Math.Max(0, frameWidth - ChromeX);
        var screenHeight = Math.Max(0, frameHeight - ChromeY);
        var safeArea = screenHeight <= 0 ? 0 : Math.Min(SafeAreaHeight, Math.Floor(screenHeight / 2));
        var contentWidth = screenWidth;
        var contentHeight = Math.Max(0, screenHeight - safeArea * 2);
        return new ServicePreviewViewportLayout(
            stretch: false,
            showFrame: true,
            frameWidth: frameWidth,
            frameHeight: frameHeight,
            screenWidth: screenWidth,
            screenHeight: screenHeight,
            contentWidth: contentWidth,
            contentHeight: contentHeight,
            safeAreaHeight: safeArea);
    }

    static double Sanitize(double value) =>
        double.IsNaN(value) || double.IsInfinity(value) || value < 0 ? 0 : value;
}

public readonly struct ServicePreviewViewportLayout
{
    public ServicePreviewViewportLayout(
        bool stretch,
        bool showFrame,
        double frameWidth,
        double frameHeight,
        double screenWidth,
        double screenHeight,
        double contentWidth,
        double contentHeight,
        double safeAreaHeight)
    {
        Stretch = stretch;
        ShowFrame = showFrame;
        FrameWidth = frameWidth;
        FrameHeight = frameHeight;
        ScreenWidth = screenWidth;
        ScreenHeight = screenHeight;
        ContentWidth = contentWidth;
        ContentHeight = contentHeight;
        SafeAreaHeight = safeAreaHeight;
    }

    public bool Stretch { get; }
    public bool ShowFrame { get; }
    public double FrameWidth { get; }
    public double FrameHeight { get; }
    public double ScreenWidth { get; }
    public double ScreenHeight { get; }
    public double ContentWidth { get; }
    public double ContentHeight { get; }
    public double SafeAreaHeight { get; }
    public double Width => ContentWidth;
    public double Height => ContentHeight;
}
