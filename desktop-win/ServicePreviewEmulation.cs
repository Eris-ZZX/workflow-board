using System.Globalization;

namespace WorkflowBoard;

/// <summary>
/// Builds Chrome DevTools Protocol payloads for mobile preview emulation.
/// Kept free of WebView2 types so desktop-win.Tests can cover the JSON.
/// </summary>
public static class ServicePreviewEmulation
{
    public const string DeviceMetricsOverride = "Emulation.setDeviceMetricsOverride";
    public const string ClearDeviceMetricsOverride = "Emulation.clearDeviceMetricsOverride";
    public const string TouchEmulationEnabled = "Emulation.setTouchEmulationEnabled";
    public const string EmitTouchEventsForMouse = "Emulation.setEmitTouchEventsForMouse";

    public static int ViewportPixels(double dip) =>
        dip <= 0 || double.IsNaN(dip) || double.IsInfinity(dip) ? 0 : (int)Math.Round(dip);

    public static string DeviceMetricsOverrideJson(int width, int height)
    {
        var w = Math.Max(0, width);
        var h = Math.Max(0, height);
        return "{\"width\":" + w.ToString(CultureInfo.InvariantCulture)
            + ",\"height\":" + h.ToString(CultureInfo.InvariantCulture)
            + ",\"deviceScaleFactor\":0,\"mobile\":true}";
    }

    public static string ClearDeviceMetricsOverrideJson() => "{}";

    public static string TouchEmulationJson(bool enabled) =>
        enabled
            ? "{\"enabled\":true,\"maxTouchPoints\":5}"
            : "{\"enabled\":false}";

    public static string EmitTouchEventsForMouseJson(bool enabled) =>
        enabled
            ? "{\"enabled\":true,\"configuration\":\"mobile\"}"
            : "{\"enabled\":false,\"configuration\":\"desktop\"}";

    public static IReadOnlyList<ServicePreviewCdpCall> EnableMobileCalls(int width, int height) =>
        new[]
        {
            new ServicePreviewCdpCall(DeviceMetricsOverride, DeviceMetricsOverrideJson(width, height)),
            new ServicePreviewCdpCall(TouchEmulationEnabled, TouchEmulationJson(true)),
            new ServicePreviewCdpCall(EmitTouchEventsForMouse, EmitTouchEventsForMouseJson(true)),
        };

    public static IReadOnlyList<ServicePreviewCdpCall> DisableMobileCalls() =>
        new[]
        {
            new ServicePreviewCdpCall(EmitTouchEventsForMouse, EmitTouchEventsForMouseJson(false)),
            new ServicePreviewCdpCall(TouchEmulationEnabled, TouchEmulationJson(false)),
            new ServicePreviewCdpCall(ClearDeviceMetricsOverride, ClearDeviceMetricsOverrideJson()),
        };

    public static IReadOnlyList<ServicePreviewCdpCall> ResizeMobileCalls(int width, int height) =>
        new[]
        {
            new ServicePreviewCdpCall(DeviceMetricsOverride, DeviceMetricsOverrideJson(width, height)),
        };
}

public readonly struct ServicePreviewCdpCall
{
    public ServicePreviewCdpCall(string method, string parametersJson)
    {
        Method = method;
        ParametersJson = parametersJson;
    }

    public string Method { get; }
    public string ParametersJson { get; }
}
