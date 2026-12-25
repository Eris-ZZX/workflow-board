using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace WorkflowBoard;

public partial class ServiceWebViewHost : UserControl
{
    ServiceWebViewManager? _manager;
    string _serviceId = "";
    string _initialUrl = "";
    string _currentUrl = "";
    PlaceholderKind _placeholder = PlaceholderKind.None;

    public ServiceWebViewHost()
    {
        InitializeComponent();
        SizeChanged += (_, _) => ClipRounded(PageClip);
    }

    public event EventHandler? BackToListRequested;
    public event EventHandler? ClosePageRequested;
    public event EventHandler<string>? OpenExternalRequested;
    public event EventHandler? StartAndOpenRequested;

    public string ServiceId => _serviceId;
    public string InitialUrl => _initialUrl;
    public string CurrentUrl => string.IsNullOrWhiteSpace(_currentUrl) ? _initialUrl : _currentUrl;
    public Panel WebViewPanel => WebViewHost;

    public void Attach(ServiceWebViewManager manager)
    {
        if (_manager != null)
        {
            _manager.NavigationStateChanged -= OnNavigationStateChanged;
            _manager.OpenExternalRequested -= OnManagerOpenExternal;
        }
        _manager = manager;
        _manager.NavigationStateChanged += OnNavigationStateChanged;
        _manager.OpenExternalRequested += OnManagerOpenExternal;
    }

    public void BindService(string serviceId, string name, int port, string initialUrl)
    {
        _serviceId = serviceId;
        _initialUrl = initialUrl;
        _currentUrl = initialUrl;
        ServiceNameText.Text = name;
        PortBadgeText.Text = port > 0 ? ":" + port : "";
        PortBadge.Visibility = port > 0 ? Visibility.Visible : Visibility.Collapsed;
        UrlText.Text = initialUrl;
        UrlText.ToolTip = initialUrl;
        SyncNavButtons();
    }

    public void ShowBrowser()
    {
        _placeholder = PlaceholderKind.None;
        PlaceholderCard.Visibility = Visibility.Collapsed;
        WebViewHost.Visibility = Visibility.Visible;
        SyncChromeFromManager();
    }

    public void ShowNotRunning(string name, int port, bool starting)
    {
        _placeholder = starting ? PlaceholderKind.Starting : PlaceholderKind.NotRunning;
        WebViewHost.Visibility = Visibility.Collapsed;
        PlaceholderCard.Visibility = Visibility.Visible;
        PlaceholderTitle.Text = starting ? "服务正在启动" : "服务未运行";
        PlaceholderBody.Text = starting
            ? $"{name}{(port > 0 ? " · :" + port : "")} 正在启动。端口就绪后会自动打开初始页面。"
            : $"{name}{(port > 0 ? " · :" + port : "")} 当前未运行。启动后即可在软件内打开页面。";
        PlaceholderPrimaryButton.Content = starting ? "正在启动…" : "启动并打开";
        PlaceholderPrimaryButton.IsEnabled = !starting;
        PlaceholderPrimaryButton.Visibility = Visibility.Visible;
        SetNavEnabled(false);
        UrlText.Text = _initialUrl;
        UrlText.ToolTip = _initialUrl;
    }

    public void ShowRuntimeMissing(string message)
    {
        _placeholder = PlaceholderKind.RuntimeMissing;
        WebViewHost.Visibility = Visibility.Collapsed;
        PlaceholderCard.Visibility = Visibility.Visible;
        PlaceholderTitle.Text = "无法在软件内打开页面";
        PlaceholderBody.Text = string.IsNullOrWhiteSpace(message)
            ? "本机 WebView2 不可用。可以用外部浏览器打开当前服务。"
            : message;
        PlaceholderPrimaryButton.Content = "用外部浏览器打开";
        PlaceholderPrimaryButton.IsEnabled = true;
        PlaceholderPrimaryButton.Visibility = Visibility.Visible;
        SetNavEnabled(false);
        UrlText.Text = CurrentUrl;
        UrlText.ToolTip = CurrentUrl;
    }

    public void HideBrowserSurface()
    {
        WebViewHost.Visibility = Visibility.Collapsed;
        _manager?.HideAll();
    }

    public void SyncChromeFromManager()
    {
        if (_manager is null) return;
        var url = _manager.CurrentUrl;
        if (!string.IsNullOrWhiteSpace(url))
            _currentUrl = url;
        UrlText.Text = CurrentUrl;
        UrlText.ToolTip = CurrentUrl;
        SyncNavButtons();
    }

    void RoundedClip_SizeChanged(object sender, SizeChangedEventArgs e) => ClipRounded(sender as FrameworkElement);

    static void ClipRounded(FrameworkElement? element)
    {
        if (element is null || element.ActualWidth <= 0 || element.ActualHeight <= 0) return;
        var radius = 15d;
        if (element.Tag is string tag && double.TryParse(tag, out var parsed))
            radius = parsed;
        element.Clip = new RectangleGeometry(
            new Rect(0, 0, element.ActualWidth, element.ActualHeight),
            radius,
            radius);
    }

    void OnNavigationStateChanged(object? sender, EventArgs e) => SyncChromeFromManager();

    void OnManagerOpenExternal(object? sender, string url) => OpenExternalRequested?.Invoke(this, url);

    void BackToList_Click(object sender, RoutedEventArgs e) => BackToListRequested?.Invoke(this, EventArgs.Empty);

    void ClosePage_Click(object sender, RoutedEventArgs e) => ClosePageRequested?.Invoke(this, EventArgs.Empty);

    void OpenExternal_Click(object sender, RoutedEventArgs e)
    {
        var url = CurrentUrl;
        if (!string.IsNullOrWhiteSpace(url))
            OpenExternalRequested?.Invoke(this, url);
    }

    void GoBack_Click(object sender, RoutedEventArgs e) => _manager?.GoBack();
    void GoForward_Click(object sender, RoutedEventArgs e) => _manager?.GoForward();
    void Reload_Click(object sender, RoutedEventArgs e) => _manager?.Reload();
    void Reset_Click(object sender, RoutedEventArgs e) => _manager?.ResetToInitial();

    void PlaceholderPrimary_Click(object sender, RoutedEventArgs e)
    {
        if (_placeholder == PlaceholderKind.RuntimeMissing)
        {
            var url = CurrentUrl;
            if (!string.IsNullOrWhiteSpace(url))
                OpenExternalRequested?.Invoke(this, url);
            return;
        }
        StartAndOpenRequested?.Invoke(this, EventArgs.Empty);
    }

    void SyncNavButtons()
    {
        var ready = _placeholder == PlaceholderKind.None && _manager?.ActivePage != null;
        BackButton.IsEnabled = ready && _manager!.CanGoBack;
        ForwardButton.IsEnabled = ready && _manager!.CanGoForward;
        SetNavEnabled(ready);
        if (ready)
        {
            BackButton.IsEnabled = _manager!.CanGoBack;
            ForwardButton.IsEnabled = _manager.CanGoForward;
        }
    }

    void SetNavEnabled(bool enabled)
    {
        BackButton.IsEnabled = enabled && (_manager?.CanGoBack ?? false);
        ForwardButton.IsEnabled = enabled && (_manager?.CanGoForward ?? false);
    }

    enum PlaceholderKind
    {
        None,
        NotRunning,
        Starting,
        RuntimeMissing,
    }
}
