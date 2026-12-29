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
    }

    [Fact]
    public void Tall_window_uses_the_390_by_844_phone_viewport()
    {
        var layout = ServicePreviewViewport.Compute(mobile: true, 1020, 900);
        Assert.False(layout.Stretch);
        Assert.True(layout.ShowFrame);
        Assert.Equal(ServicePreviewViewport.MobileWidth, layout.Width);
        Assert.Equal(ServicePreviewViewport.MobileMaxHeight, layout.Height);
        Assert.Equal(390, layout.Width);
        Assert.Equal(844, layout.Height);
    }

    [Fact]
    public void Short_window_fits_remaining_height_inside_the_insets()
    {
        var layout = ServicePreviewViewport.Compute(mobile: true, 1020, 500);
        Assert.True(layout.ShowFrame);
        Assert.Equal(390, layout.Width);
        Assert.Equal(500 - ServicePreviewViewport.MobileInset * 2, layout.Height);
        Assert.True(layout.Height < ServicePreviewViewport.MobileMaxHeight);
    }

    [Fact]
    public void Narrow_window_clamps_width_to_the_available_host()
    {
        var layout = ServicePreviewViewport.Compute(mobile: true, 360, 700);
        Assert.True(layout.ShowFrame);
        Assert.Equal(360 - ServicePreviewViewport.MobileInset * 2, layout.Width);
        Assert.True(layout.Width < ServicePreviewViewport.MobileWidth);
        Assert.Equal(700 - ServicePreviewViewport.MobileInset * 2, layout.Height);
    }

    [Fact]
    public void Invalid_host_size_collapses_to_zero_instead_of_overflowing()
    {
        var desktop = ServicePreviewViewport.Compute(false, double.NaN, -20);
        Assert.Equal(0, desktop.Width);
        Assert.Equal(0, desktop.Height);

        var mobile = ServicePreviewViewport.Compute(true, 10, 10);
        Assert.Equal(0, mobile.Width);
        Assert.Equal(0, mobile.Height);
        Assert.True(mobile.ShowFrame);
    }
}
