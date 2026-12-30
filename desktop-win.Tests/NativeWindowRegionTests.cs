using WorkflowBoard;

namespace WorkflowBoard.Desktop.Tests;

public class NativeWindowRegionTests
{
    [Fact]
    public void ComputeRoundRectParams_scales_dip_size_and_radius_by_dpi()
    {
        var p = NativeWindowRegion.ComputeRoundRectParams(390, 844, 24, 1.0, 1.0);
        Assert.Equal(390, p.PixelWidth);
        Assert.Equal(844, p.PixelHeight);
        Assert.Equal(24, p.PixelRadiusX);
        Assert.Equal(24, p.PixelRadiusY);
        Assert.Equal(391, p.Right);
        Assert.Equal(845, p.Bottom);
        Assert.Equal(48, p.EllipseWidth);
        Assert.Equal(48, p.EllipseHeight);
    }

    [Fact]
    public void ComputeRoundRectParams_uses_independent_x_and_y_dpi_scales()
    {
        var p = NativeWindowRegion.ComputeRoundRectParams(390, 844, 24, 1.25, 1.5);
        Assert.Equal(488, p.PixelWidth);
        Assert.Equal(1266, p.PixelHeight);
        Assert.Equal(30, p.PixelRadiusX);
        Assert.Equal(36, p.PixelRadiusY);
        Assert.Equal(489, p.Right);
        Assert.Equal(1267, p.Bottom);
        Assert.Equal(60, p.EllipseWidth);
        Assert.Equal(72, p.EllipseHeight);
    }

    [Theory]
    [InlineData(0, 844, 24, 1, 1, 0, 844, 0, 24)]
    [InlineData(390, 0, 24, 1, 1, 390, 0, 24, 0)]
    [InlineData(-10, -20, -4, 1, 1, 0, 0, 0, 0)]
    [InlineData(double.NaN, 100, 24, 1, 1, 0, 100, 0, 24)]
    [InlineData(40, 40, 24, 1, 1, 40, 40, 20, 20)]
    [InlineData(390, 844, 24, 0, -2, 390, 844, 24, 24)]
    public void ComputeRoundRectParams_clamps_invalid_or_oversized_inputs(
        double width,
        double height,
        double radius,
        double scaleX,
        double scaleY,
        int expectedWidth,
        int expectedHeight,
        int expectedRadiusX,
        int expectedRadiusY)
    {
        var p = NativeWindowRegion.ComputeRoundRectParams(width, height, radius, scaleX, scaleY);
        Assert.Equal(expectedWidth, p.PixelWidth);
        Assert.Equal(expectedHeight, p.PixelHeight);
        Assert.Equal(expectedRadiusX, p.PixelRadiusX);
        Assert.Equal(expectedRadiusY, p.PixelRadiusY);
        Assert.Equal(expectedWidth + 1, p.Right);
        Assert.Equal(expectedHeight + 1, p.Bottom);
        Assert.True(p.EllipseWidth <= expectedWidth);
        Assert.True(p.EllipseHeight <= expectedHeight);
    }
}
