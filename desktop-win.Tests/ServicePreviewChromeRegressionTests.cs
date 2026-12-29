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
        Assert.Contains("x:Name=\"WebViewHost\"", host);

        Assert.Contains("Emulation.setTouchEmulationEnabled", manager);
        Assert.Contains("maxTouchPoints", manager);
        Assert.Contains("enabled", manager);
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
