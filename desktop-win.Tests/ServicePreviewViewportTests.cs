using WorkflowBoard;

namespace WorkflowBoard.Desktop.Tests;

public class ServicePreviewViewportTests
{
    [Fact]
    public void Desktop_fills_the_host_without_a_phone_frame()
    {
        var layout = ServicePreviewViewport.Compute(mobile: false, 1020, 480);
        Assert.True(layout.Stretch);
        Assert.False(layout.ShowFrame);
        Assert.Equal(1020, layout.Width);
        Assert.Equal(480, layout.Height);
        Assert.Equal(1020, layout.FrameWidth);
        Assert.Equal(480, layout.FrameHeight);
        Assert.Equal(0, layout.SafeAreaHeight);
    }

    [Fact]
    public void Tall_window_keeps_phone_screen_at_390_by_844_and_webview_minus_safe_areas()
    {
        var layout = ServicePreviewViewport.Compute(mobile: true, 1020, 960);
        Assert.False(layout.Stretch);
        Assert.True(layout.ShowFrame);
        Assert.Equal(390, layout.ScreenWidth);
        Assert.Equal(844, layout.ScreenHeight);
        Assert.Equal(390, layout.ContentWidth);
        Assert.Equal(844 - ServicePreviewViewport.SafeAreaTotal, layout.ContentHeight);
        Assert.Equal(808, layout.ContentHeight);
        Assert.Equal(18, layout.SafeAreaHeight);
        Assert.Equal(390 + ServicePreviewViewport.ChromeX, layout.FrameWidth);
        Assert.Equal(844 + ServicePreviewViewport.ChromeY, layout.FrameHeight);
        Assert.True(layout.FrameWidth > layout.ContentWidth);
        Assert.True(layout.FrameHeight > layout.ScreenHeight);
    }

    [Fact]
    public void Short_window_fits_the_outer_frame_inside_the_insets()
    {
        var layout = ServicePreviewViewport.Compute(mobile: true, 1020, 500);
        Assert.True(layout.ShowFrame);
        Assert.Equal(390, layout.ContentWidth);
        Assert.Equal(500 - ServicePreviewViewport.MobileInset * 2, layout.FrameHeight);
        Assert.Equal(layout.FrameHeight - ServicePreviewViewport.ChromeY, layout.ScreenHeight);
        Assert.Equal(layout.ScreenHeight - ServicePreviewViewport.SafeAreaTotal, layout.ContentHeight);
        Assert.True(layout.ScreenHeight < ServicePreviewViewport.MobileMaxHeight);
        Assert.True(layout.ContentHeight < layout.ScreenHeight);
        Assert.True(layout.FrameHeight + ServicePreviewViewport.MobileInset * 2 <= 500);
    }

    [Fact]
    public void Narrow_window_clamps_the_outer_frame_and_keeps_chrome_inside()
    {
        var layout = ServicePreviewViewport.Compute(mobile: true, 360, 700);
        Assert.True(layout.ShowFrame);
        Assert.Equal(360 - ServicePreviewViewport.MobileInset * 2, layout.FrameWidth);
        Assert.Equal(layout.FrameWidth - ServicePreviewViewport.ChromeX, layout.ContentWidth);
        Assert.True(layout.ContentWidth < ServicePreviewViewport.MobileWidth);
        Assert.Equal(700 - ServicePreviewViewport.MobileInset * 2, layout.FrameHeight);
        Assert.Equal(layout.FrameHeight - ServicePreviewViewport.ChromeY - ServicePreviewViewport.SafeAreaTotal, layout.ContentHeight);
        Assert.True(layout.FrameWidth + ServicePreviewViewport.MobileInset * 2 <= 360);
    }

    [Fact]
    public void Scheme_b_uses_5px_integer_bezel_and_concentric_18_23_radii()
    {
        Assert.Equal(1, ServicePreviewViewport.MobileFrameBorder);
        Assert.Equal(3, ServicePreviewViewport.MobileBezel);
        Assert.Equal(ServicePreviewViewport.MobileBezel, ServicePreviewViewport.MobilePadding);
        Assert.Equal(1, ServicePreviewViewport.MobileInnerBorder);
        Assert.Equal(5, ServicePreviewViewport.ChromePerSide);
        Assert.Equal(10, ServicePreviewViewport.ChromeX);
        Assert.Equal(10, ServicePreviewViewport.ChromeY);

        Assert.Equal(18, ServicePreviewViewport.ScreenCornerRadius);
        Assert.Equal(19, ServicePreviewViewport.MobileInnerCornerRadius);
        Assert.Equal(22, ServicePreviewViewport.MobileBezelInnerRadius);
        Assert.Equal(23, ServicePreviewViewport.MobileCornerRadius);
        Assert.Equal(
            ServicePreviewViewport.MobileCornerRadius,
            ServicePreviewViewport.ScreenCornerRadius + ServicePreviewViewport.ChromePerSide);
        Assert.Equal(
            ServicePreviewViewport.MobileBezelInnerRadius,
            ServicePreviewViewport.MobileCornerRadius - ServicePreviewViewport.MobileFrameBorder);
        Assert.Equal(18, ServicePreviewViewport.SafeAreaHeight);
        Assert.Equal(36, ServicePreviewViewport.SafeAreaTotal);
        Assert.True(ServicePreviewViewport.SafeAreaHeight >= ServicePreviewViewport.ScreenCornerRadius);
    }

    [Fact]
    public void Invalid_host_size_collapses_to_zero_instead_of_overflowing()
    {
        var desktop = ServicePreviewViewport.Compute(false, double.NaN, -20);
        Assert.Equal(0, desktop.Width);
        Assert.Equal(0, desktop.Height);

        var mobile = ServicePreviewViewport.Compute(true, 10, 10);
        Assert.Equal(0, mobile.FrameWidth);
        Assert.Equal(0, mobile.FrameHeight);
        Assert.Equal(0, mobile.ContentWidth);
        Assert.Equal(0, mobile.ContentHeight);
        Assert.Equal(0, mobile.SafeAreaHeight);
        Assert.True(mobile.ShowFrame);
    }
}
