namespace WorkflowBoard;

/// <summary>
/// Keeps HwndHost / WebView2 surfaces out of WPF enter animations.
/// RenderTransform or Opacity on those ancestors breaks native hit-testing and IME focus.
/// </summary>
public static class UiMotionHostPolicy
{
    public static bool CanAnimateWindow(string? windowTypeName) =>
        !string.Equals(windowTypeName, "MainWindow", StringComparison.Ordinal);

    public static bool CanAnimateElement(string? elementName) =>
        elementName is not ("ChromeRoot" or "ServicePageHost");

    public static bool ClearsRenderTransformAfterEnter => true;
}
