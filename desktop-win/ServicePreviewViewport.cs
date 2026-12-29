namespace WorkflowBoard;

/// <summary>
/// Pure layout math for the embedded service preview: desktop fill versus a
/// centered 390×844 phone viewport that shrinks to the remaining host size.
/// </summary>
public static class ServicePreviewViewport
{
    public const double MobileWidth = 390;
    public const double MobileMaxHeight = 844;
    public const double MobileInset = 12;

    public static ServicePreviewViewportLayout Compute(bool mobile, double containerWidth, double containerHeight)
    {
        var width = Sanitize(containerWidth);
        var height = Sanitize(containerHeight);
        if (!mobile)
        {
            return new ServicePreviewViewportLayout(
                stretch: true,
                showFrame: false,
                width: width,
                height: height);
        }

        var innerWidth = Math.Max(0, width - MobileInset * 2);
        var innerHeight = Math.Max(0, height - MobileInset * 2);
        var targetWidth = innerWidth <= 0 ? 0 : Math.Min(MobileWidth, innerWidth);
        var targetHeight = innerHeight <= 0 ? 0 : Math.Min(MobileMaxHeight, innerHeight);
        return new ServicePreviewViewportLayout(
            stretch: false,
            showFrame: true,
            width: targetWidth,
            height: targetHeight);
    }

    static double Sanitize(double value) =>
        double.IsNaN(value) || double.IsInfinity(value) || value < 0 ? 0 : value;
}

public readonly struct ServicePreviewViewportLayout
{
    public ServicePreviewViewportLayout(bool stretch, bool showFrame, double width, double height)
    {
        Stretch = stretch;
        ShowFrame = showFrame;
        Width = width;
        Height = height;
    }

    public bool Stretch { get; }
    public bool ShowFrame { get; }
    public double Width { get; }
    public double Height { get; }
}
