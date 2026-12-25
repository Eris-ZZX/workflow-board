using WorkflowBoard;

namespace WorkflowBoard.Desktop.Tests;

public class WebViewInputRegressionTests
{
    [Fact]
    public void Motion_policy_skips_webview_host_chain_and_clears_transforms()
    {
        Assert.False(UiMotionHostPolicy.CanAnimateWindow("MainWindow"));
        Assert.True(UiMotionHostPolicy.CanAnimateWindow("RepoPickerWindow"));
        Assert.True(UiMotionHostPolicy.CanAnimateWindow("SecretsWindow"));
        Assert.True(UiMotionHostPolicy.CanAnimateWindow("ServiceEditorWindow"));
        Assert.False(UiMotionHostPolicy.CanAnimateElement("ChromeRoot"));
        Assert.False(UiMotionHostPolicy.CanAnimateElement("ServicePageHost"));
        Assert.True(UiMotionHostPolicy.CanAnimateElement("BoardPane"));
        Assert.True(UiMotionHostPolicy.CanAnimateElement("ServicesPane"));
        Assert.True(UiMotionHostPolicy.ClearsRenderTransformAfterEnter);

        var root = FindRepoRoot();
        var main = File.ReadAllText(Path.Combine(root, "desktop-win", "MainWindow.xaml.cs"));
        var player = File.ReadAllText(Path.Combine(root, "desktop-win", "UiMotionPlayer.cs"));

        Assert.DoesNotContain("PlayEnter(ChromeRoot", main);
        Assert.DoesNotContain("PlayEnter(ServicePageHost", main);
        Assert.DoesNotContain("PlayEnter(_vm.ShowPageChrome ? ServicePageHost", main);
        Assert.Contains("PlayEnter(_vm.ShowBoard ? BoardPane : ServicesPane", main);
        Assert.Contains("CanAnimateWindow(window.GetType().Name)", player);
        Assert.Contains("CanAnimateElement(element.Name)", player);
        Assert.Contains("ClearValue(UIElement.RenderTransformProperty)", player);
        Assert.Contains("ContainsHwndHost", player);
    }

    [Fact]
    public void WebView_default_background_is_opaque_canvas_not_transparent()
    {
        var light = ServiceWebViewAppearance.CanvasArgb(dark: false);
        var dark = ServiceWebViewAppearance.CanvasArgb(dark: true);
        Assert.Equal(255, light.A);
        Assert.Equal(255, dark.A);
        Assert.True(ServiceWebViewAppearance.IsOpaque(light.A));
        Assert.True(ServiceWebViewAppearance.IsOpaque(dark.A));
        Assert.Equal((byte)0xF8, light.R);
        Assert.Equal((byte)0x11, dark.R);

        var manager = File.ReadAllText(Path.Combine(FindRepoRoot(), "desktop-win", "ServiceWebViewManager.cs"));
        Assert.DoesNotContain("Color.Transparent", manager);
        Assert.Contains("DefaultBackgroundColor = CanvasColor()", manager);
        Assert.Contains("Focusable = true", manager);
        Assert.Contains("KeyboardNavigation.SetIsTabStop(view, true)", manager);
        Assert.Contains("FocusActiveView()", manager);
        Assert.Contains("IsScriptEnabled = true", manager);
        Assert.Contains("AreDefaultScriptDialogsEnabled = true", manager);
        Assert.Contains("IsWebMessageEnabled = true", manager);
        Assert.Contains("AreDevToolsEnabled = true", manager);

        var hostXaml = File.ReadAllText(Path.Combine(FindRepoRoot(), "desktop-win", "ServiceWebViewHost.xaml"));
        Assert.Contains("x:Name=\"PlaceholderCard\"", hostXaml);
        Assert.Contains("IsHitTestVisible=\"False\"", hostXaml);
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
