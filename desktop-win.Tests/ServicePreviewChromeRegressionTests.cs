namespace WorkflowBoard.Desktop.Tests;

public class ServicePreviewChromeRegressionTests
{
    [Fact]
    public void Preview_toolbar_exposes_mobile_toggle_and_service_controls()
    {
        var root = FindRepoRoot();
        var xaml = File.ReadAllText(Path.Combine(root, "desktop-win", "MainWindow.xaml"));
        var host = File.ReadAllText(Path.Combine(root, "desktop-win", "ServiceWebViewHost.xaml"));
        var manager = File.ReadAllText(Path.Combine(root, "desktop-win", "ServiceWebViewManager.cs"));
        var main = File.ReadAllText(Path.Combine(root, "desktop-win", "MainWindow.xaml.cs"));

        Assert.Contains("x:Name=\"PageViewportButton\"", xaml);
        Assert.Contains("切换到移动端视图 (390px)", xaml);
        Assert.Contains("x:Name=\"PageStartStopButton\"", xaml);
        Assert.Contains("x:Name=\"PageRestartButton\"", xaml);
        Assert.Contains("x:Name=\"PageServiceDot\"", xaml);
        Assert.Contains("PageViewportButton", xaml);
        Assert.Contains("shell:WindowChrome.IsHitTestVisibleInChrome=\"True\"", xaml);

        Assert.Contains("x:Name=\"PhoneFrame\"", host);
        Assert.Contains("x:Name=\"PhoneInner\"", host);
        Assert.Contains("x:Name=\"WebViewHost\"", host);
        Assert.Contains("x:Name=\"PhoneTopSafe\"", host);
        Assert.Contains("x:Name=\"PhoneBottomSafe\"", host);
        Assert.Contains("CornerRadius=\"18,18,0,0\"", host);
        Assert.Contains("CornerRadius=\"0,0,18,18\"", host);
        Assert.Contains("Width=\"100\"", host);
        Assert.Contains("Height=\"3.5\"", host);
        Assert.Contains("CornerRadius=\"0\"", host);

        Assert.Contains("M2,1 L2,11 L11,6 Z", xaml);
        Assert.Contains("M1,1 H9 V9 H1 Z", xaml);
        Assert.Contains("M9.6,3.2 A4.2,4.2 0 1 0 10.2,7.2 M9.6,1.4 V3.6 H7.4", xaml);
        Assert.Contains("UiSvcStartButton", xaml);
        Assert.Contains("UiSvcStopButton", main);
        Assert.Contains("UiSvcRestartButton", xaml);
        Assert.DoesNotContain("Content=\"启动\"", xaml);
        Assert.DoesNotContain("Content=\"重启\"", xaml);

        var hostCode = File.ReadAllText(Path.Combine(root, "desktop-win", "ServiceWebViewHost.xaml.cs"));
        Assert.Contains("MobileFrameBorder", hostCode);
        Assert.Contains("MobileBezel", hostCode);
        Assert.Contains("layout.ContentWidth", hostCode);
        Assert.Contains("layout.ContentHeight", hostCode);
        Assert.Contains("layout.FrameWidth", hostCode);
        Assert.Contains("layout.SafeAreaHeight", hostCode);
        Assert.Contains("UiPhoneBezelBg", hostCode);
        Assert.Contains("UiPhoneOuterRim", hostCode);
        Assert.Contains("UiPhoneInnerRim", hostCode);
        Assert.Contains("DropShadowEffect", hostCode);
        Assert.Contains("ScreenCornerRadius", hostCode);
        Assert.DoesNotContain("NativeWindowRegion", hostCode);
        Assert.DoesNotContain("SetWindowRgn", hostCode);
        Assert.DoesNotContain("CreateRoundRectRgn", hostCode);
        Assert.False(File.Exists(Path.Combine(root, "desktop-win", "NativeWindowRegion.cs")));

        Assert.Contains("ServicePreviewEmulation.EnableMobileCalls", manager);
        Assert.Contains("ServicePreviewEmulation.DisableMobileCalls", manager);
        Assert.Contains("maxTouchPoints", File.ReadAllText(Path.Combine(root, "desktop-win", "ServicePreviewEmulation.cs")));
        Assert.Contains("setDeviceMetricsOverride", File.ReadAllText(Path.Combine(root, "desktop-win", "ServicePreviewEmulation.cs")));
        Assert.Contains("setEmitTouchEventsForMouse", File.ReadAllText(Path.Combine(root, "desktop-win", "ServicePreviewEmulation.cs")));
        Assert.Contains("MobileUserAgent", manager);
        Assert.Contains("IsMobileViewport", manager);

        Assert.Contains("_host.Services.StartWithDeps", main);
        Assert.Contains("_host.Services.StopWithDependents", main);
        Assert.Contains("_host.Services.RestartWithDeps", main);
        Assert.Contains("ReloadPreviewKeepingUrl", main);
        Assert.DoesNotContain("StopAll()", ExtractMethod(main, "PageStartStop_Click"));
    }

    static string ExtractMethod(string source, string name)
    {
        var start = source.IndexOf("void " + name, StringComparison.Ordinal);
        Assert.True(start >= 0, name + " missing");
        var next = source.IndexOf("\n    void ", start + 1, StringComparison.Ordinal);
        if (next < 0) next = source.IndexOf("\n    async ", start + 1, StringComparison.Ordinal);
        return next < 0 ? source[start..] : source[start..next];
    }

    static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "WorkflowBoard.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("WorkflowBoard.sln not found.");
    }
}
