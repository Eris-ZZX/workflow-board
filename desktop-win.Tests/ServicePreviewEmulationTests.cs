using WorkflowBoard;

namespace WorkflowBoard.Desktop.Tests;

public class ServicePreviewEmulationTests
{
    [Fact]
    public void Mobile_enable_emits_metrics_touch_and_mouse_as_touch()
    {
        var calls = ServicePreviewEmulation.EnableMobileCalls(390, 844);
        Assert.Equal(3, calls.Count);
        Assert.Equal(ServicePreviewEmulation.DeviceMetricsOverride, calls[0].Method);
        Assert.Equal(
            "{\"width\":390,\"height\":844,\"deviceScaleFactor\":0,\"mobile\":true}",
            calls[0].ParametersJson);
        Assert.Equal(ServicePreviewEmulation.TouchEmulationEnabled, calls[1].Method);
        Assert.Equal("{\"enabled\":true,\"maxTouchPoints\":5}", calls[1].ParametersJson);
        Assert.Equal(ServicePreviewEmulation.EmitTouchEventsForMouse, calls[2].Method);
        Assert.Equal("{\"enabled\":true,\"configuration\":\"mobile\"}", calls[2].ParametersJson);
    }

    [Fact]
    public void Desktop_disable_clears_touch_mouse_emulation_and_metrics()
    {
        var calls = ServicePreviewEmulation.DisableMobileCalls();
        Assert.Equal(3, calls.Count);
        Assert.Equal(ServicePreviewEmulation.EmitTouchEventsForMouse, calls[0].Method);
        Assert.Equal("{\"enabled\":false,\"configuration\":\"desktop\"}", calls[0].ParametersJson);
        Assert.Equal(ServicePreviewEmulation.TouchEmulationEnabled, calls[1].Method);
        Assert.Equal("{\"enabled\":false}", calls[1].ParametersJson);
        Assert.Equal(ServicePreviewEmulation.ClearDeviceMetricsOverride, calls[2].Method);
        Assert.Equal("{}", calls[2].ParametersJson);
    }

    [Fact]
    public void Mobile_metrics_use_webview_height_after_safe_areas()
    {
        var layout = ServicePreviewViewport.Compute(mobile: true, 1020, 960);
        var calls = ServicePreviewEmulation.EnableMobileCalls(
            ServicePreviewEmulation.ViewportPixels(layout.ContentWidth),
            ServicePreviewEmulation.ViewportPixels(layout.ContentHeight));
        Assert.Equal(808, layout.ContentHeight);
        Assert.Equal(
            "{\"width\":390,\"height\":808,\"deviceScaleFactor\":0,\"mobile\":true}",
            calls[0].ParametersJson);
    }

    [Fact]
    public void Viewport_resize_rebuilds_device_metrics_with_the_new_size()
    {
        var first = ServicePreviewEmulation.ResizeMobileCalls(390, 808);
        var resized = ServicePreviewEmulation.ResizeMobileCalls(360, 640);
        Assert.Single(first);
        Assert.Single(resized);
        Assert.Equal(ServicePreviewEmulation.DeviceMetricsOverride, resized[0].Method);
        Assert.Equal(
            "{\"width\":360,\"height\":640,\"deviceScaleFactor\":0,\"mobile\":true}",
            resized[0].ParametersJson);
        Assert.NotEqual(first[0].ParametersJson, resized[0].ParametersJson);
        Assert.Equal(390, ServicePreviewEmulation.ViewportPixels(390.2));
        Assert.Equal(0, ServicePreviewEmulation.ViewportPixels(-4));
        Assert.Equal(0, ServicePreviewEmulation.ViewportPixels(double.NaN));
    }
}
