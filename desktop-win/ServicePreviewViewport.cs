namespace WorkflowBoard;

/// <summary>
/// Pure layout math for the embedded service preview: desktop fill versus a
/// centered phone viewport whose WebView2 content stays 390×844 while the
/// outer frame adds an integer outer rim, equal bezel padding, and inner rim.
/// </summary>
public static class ServicePreviewViewport
{
    public const double MobileWidth = 390;
    public const double MobileMaxHeight = 844;
    public const double MobileInset = 12;
    public const double MobileFrameBorder = 1;
    public const double MobilePadding = 10;
    public const double MobilePaddingX = MobilePadding;
    public const double MobilePaddingY = MobilePadding;
    public const double MobileInnerBorder = 1;
    public const double ScreenCornerRadius = 24;
    public const double MobileInnerCornerRadius = 25;
    public const double MobileCornerRadius = 35;

    public static double ChromePerSide => MobileFrameBorder + MobilePadding + MobileInnerBorder;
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
                contentWidth: width,
                contentHeight: height);
        }

        var availableWidth = Math.Max(0, width - MobileInset * 2);
        var availableHeight = Math.Max(0, height - MobileInset * 2);
        var maxFrameWidth = MobileWidth + ChromeX;
        var maxFrameHeight = MobileMaxHeight + ChromeY;
        var frameWidth = availableWidth <= 0 ? 0 : Math.Min(maxFrameWidth, availableWidth);
        var frameHeight = availableHeight <= 0 ? 0 : Math.Min(maxFrameHeight, availableHeight);
        var contentWidth = Math.Max(0, frameWidth - ChromeX);
        var contentHeight = Math.Max(0, frameHeight - ChromeY);
        return new ServicePreviewViewportLayout(
            stretch: false,
            showFrame: true,
            frameWidth: frameWidth,
            frameHeight: frameHeight,
            contentWidth: contentWidth,
            contentHeight: contentHeight);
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
        double contentWidth,
        double contentHeight)
    {
        Stretch = stretch;
        ShowFrame = showFrame;
        FrameWidth = frameWidth;
        FrameHeight = frameHeight;
        ContentWidth = contentWidth;
        ContentHeight = contentHeight;
    }

    public bool Stretch { get; }
    public bool ShowFrame { get; }
    public double FrameWidth { get; }
    public double FrameHeight { get; }
    public double ContentWidth { get; }
    public double ContentHeight { get; }
    public double Width => ContentWidth;
    public double Height => ContentHeight;
}
