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
    }

    [Fact]
    public void Tall_window_keeps_webview_content_at_390_by_844()
    {
        var layout = ServicePreviewViewport.Compute(mobile: true, 1020, 960);
        Assert.False(layout.Stretch);
        Assert.True(layout.ShowFrame);
        Assert.Equal(ServicePreviewViewport.MobileWidth, layout.ContentWidth);
        Assert.Equal(ServicePreviewViewport.MobileMaxHeight, layout.ContentHeight);
        Assert.Equal(390, layout.ContentWidth);
        Assert.Equal(844, layout.ContentHeight);
        Assert.Equal(390 + ServicePreviewViewport.ChromeX, layout.FrameWidth);
        Assert.Equal(844 + ServicePreviewViewport.ChromeY, layout.FrameHeight);
        Assert.True(layout.FrameWidth > layout.ContentWidth);
        Assert.True(layout.FrameHeight > layout.ContentHeight);
    }

    [Fact]
    public void Short_window_fits_the_outer_frame_inside_the_insets()
    {
        var layout = ServicePreviewViewport.Compute(mobile: true, 1020, 500);
        Assert.True(layout.ShowFrame);
        Assert.Equal(390, layout.ContentWidth);
        Assert.Equal(500 - ServicePreviewViewport.MobileInset * 2, layout.FrameHeight);
        Assert.Equal(layout.FrameHeight - ServicePreviewViewport.ChromeY, layout.ContentHeight);
        Assert.True(layout.ContentHeight < ServicePreviewViewport.MobileMaxHeight);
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
        Assert.True(layout.FrameWidth + ServicePreviewViewport.MobileInset * 2 <= 360);
    }

    [Fact]
    public void Chrome_insets_keep_the_square_webview_inside_the_rounded_corners()
    {
        var inset = ServicePreviewViewport.MobileFrameBorder
            + ServicePreviewViewport.MobilePaddingX
            + ServicePreviewViewport.MobileInnerBorder;
        var radius = ServicePreviewViewport.MobileCornerRadius;
        var cornerClearance = radius * (1 - 1 / Math.Sqrt(2));
        Assert.True(inset > cornerClearance);
        Assert.Equal(21, ServicePreviewViewport.ChromeX);
        Assert.Equal(25, ServicePreviewViewport.ChromeY);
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
        Assert.True(mobile.ShowFrame);
    }
}
