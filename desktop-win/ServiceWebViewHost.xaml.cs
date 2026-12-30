using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Microsoft.Web.WebView2.Wpf;

namespace WorkflowBoard;

public partial class ServiceWebViewHost : UserControl
{
    ServiceWebViewManager? _manager;
    string _serviceId = "";
    string _serviceName = "";
    int _port;
    string _initialUrl = "";
    string _currentUrl = "";
    bool _mobileViewport;
    bool _applyingClip;
    PlaceholderKind _placeholder = PlaceholderKind.None;

    public ServiceWebViewHost()
    {
        InitializeComponent();
        WebViewHost.LayoutUpdated += (_, _) => ApplyScreenClip();
        ApplyViewportLayout();
    }

    public event EventHandler? BackToListRequested;
    public event EventHandler? ClosePageRequested;
    public event EventHandler<string>? OpenExternalRequested;
    public event EventHandler? StartAndOpenRequested;
    public event EventHandler? ChromeChanged;

    public string ServiceId => _serviceId;
    public string ServiceName => _serviceName;
    public int Port => _port;
    public string InitialUrl => _initialUrl;
    public string CurrentUrl => string.IsNullOrWhiteSpace(_currentUrl) ? _initialUrl : _currentUrl;
    public Panel WebViewPanel => WebViewHost;
    public bool NavReady => _placeholder == PlaceholderKind.None && _manager?.ActivePage != null;
    public bool CanGoBack => NavReady && _manager!.CanGoBack;
    public bool CanGoForward => NavReady && _manager!.CanGoForward;
    public bool IsMobileViewport => _mobileViewport;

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
        ApplyViewportLayout();
    }

    public void BindService(string serviceId, string name, int port, string initialUrl)
    {
        var nextCurrent = ServicePageUrls.CurrentUrlAfterBind(_serviceId, _currentUrl, serviceId, initialUrl);
        _serviceId = serviceId;
        _serviceName = name;
        _port = port;
        _initialUrl = initialUrl;
        _currentUrl = nextCurrent;
        RaiseChromeChanged();
    }

    public void SetMobileViewport(bool mobile)
    {
        _mobileViewport = mobile;
        ApplyViewportLayout();
    }

    public void ShowBrowser()
    {
        _placeholder = PlaceholderKind.None;
        PlaceholderCard.Visibility = Visibility.Collapsed;
        PlaceholderCard.IsHitTestVisible = false;
        PhoneFrame.Visibility = Visibility.Visible;
        WebViewHost.Visibility = Visibility.Visible;
        ApplyViewportLayout();
        SyncChromeFromManager();
    }

    public void ShowNotRunning(string name, int port, bool starting)
    {
        _placeholder = starting ? PlaceholderKind.Starting : PlaceholderKind.NotRunning;
        _serviceName = name;
        _port = port;
        PhoneFrame.Visibility = Visibility.Collapsed;
        WebViewHost.Visibility = Visibility.Collapsed;
        PlaceholderCard.Visibility = Visibility.Visible;
        PlaceholderCard.IsHitTestVisible = true;
        PlaceholderTitle.Text = starting ? "服务正在启动" : "服务未运行";
        PlaceholderBody.Text = starting
            ? $"{name}{(port > 0 ? " · :" + port : "")} 正在启动。端口就绪后会自动打开当前页面。"
            : $"{name}{(port > 0 ? " · :" + port : "")} 当前未运行。启动后即可在软件内打开页面。";
        PlaceholderPrimaryButton.Content = starting ? "正在启动…" : "启动并打开";
        PlaceholderPrimaryButton.IsEnabled = !starting;
        PlaceholderPrimaryButton.Visibility = Visibility.Visible;
        RaiseChromeChanged();
    }

    public void ShowRuntimeMissing(string message)
    {
        _placeholder = PlaceholderKind.RuntimeMissing;
        PhoneFrame.Visibility = Visibility.Collapsed;
        WebViewHost.Visibility = Visibility.Collapsed;
        PlaceholderCard.Visibility = Visibility.Visible;
        PlaceholderCard.IsHitTestVisible = true;
        PlaceholderTitle.Text = "无法在软件内打开页面";
        PlaceholderBody.Text = string.IsNullOrWhiteSpace(message)
            ? "本机 WebView2 不可用。可以用外部浏览器打开当前服务。"
            : message;
        PlaceholderPrimaryButton.Content = "用外部浏览器打开";
        PlaceholderPrimaryButton.IsEnabled = true;
        PlaceholderPrimaryButton.Visibility = Visibility.Visible;
        RaiseChromeChanged();
    }

    public void HideBrowserSurface()
    {
        PhoneFrame.Visibility = Visibility.Collapsed;
        WebViewHost.Visibility = Visibility.Collapsed;
        _manager?.HideAll();
        RaiseChromeChanged();
    }

    public void SyncChromeFromManager()
    {
        if (_manager is null) return;
        var url = _manager.CurrentUrl;
        if (!string.IsNullOrWhiteSpace(url))
            _currentUrl = url;
        RaiseChromeChanged();
    }

    public void GoBack() => _manager?.GoBack();
    public void GoForward() => _manager?.GoForward();
    public void Reload() => _manager?.Reload();
    public void ResetToInitial() => _manager?.ResetToInitial();

    public void RequestClosePage() => ClosePageRequested?.Invoke(this, EventArgs.Empty);

    public void RequestOpenExternal()
    {
        var url = CurrentUrl;
        if (!string.IsNullOrWhiteSpace(url))
            OpenExternalRequested?.Invoke(this, url);
    }

    void OnViewportSizeChanged(object sender, SizeChangedEventArgs e) => ApplyViewportLayout();

    void ApplyViewportLayout()
    {
        if (PhoneFrame is null || PhoneInner is null || WebViewHost is null) return;

        var layout = ServicePreviewViewport.Compute(_mobileViewport, ActualWidth, ActualHeight);
        if (layout.Stretch || !layout.ShowFrame)
        {
            PhoneFrame.ClearValue(WidthProperty);
            PhoneFrame.ClearValue(HeightProperty);
            PhoneFrame.HorizontalAlignment = HorizontalAlignment.Stretch;
            PhoneFrame.VerticalAlignment = VerticalAlignment.Stretch;
            PhoneFrame.BorderThickness = new Thickness(0);
            PhoneFrame.CornerRadius = new CornerRadius(0);
            PhoneFrame.Padding = new Thickness(0);
            PhoneFrame.Effect = null;
            PhoneFrame.SetResourceReference(Border.BackgroundProperty, "UiCanvas");
            PhoneFrame.SetResourceReference(Border.BorderBrushProperty, "UiPhoneOuterRim");
            PhoneInner.ClearValue(WidthProperty);
            PhoneInner.ClearValue(HeightProperty);
            PhoneInner.BorderThickness = new Thickness(0);
            PhoneInner.CornerRadius = new CornerRadius(0);
            PhoneInner.SetResourceReference(Border.BackgroundProperty, "UiCanvas");
            PhoneInner.SetResourceReference(Border.BorderBrushProperty, "UiPhoneInnerRim");
            WebViewHost.ClearValue(WidthProperty);
            WebViewHost.ClearValue(HeightProperty);
            WebViewHost.HorizontalAlignment = HorizontalAlignment.Stretch;
            WebViewHost.VerticalAlignment = VerticalAlignment.Stretch;
            _manager?.ApplyHostSize(stretch: true, 0, 0);
            ApplyScreenClip();
            return;
        }

        PhoneFrame.Width = layout.FrameWidth;
        PhoneFrame.Height = layout.FrameHeight;
        PhoneFrame.HorizontalAlignment = HorizontalAlignment.Center;
        PhoneFrame.VerticalAlignment = VerticalAlignment.Center;
        PhoneFrame.BorderThickness = new Thickness(ServicePreviewViewport.MobileFrameBorder);
        PhoneFrame.CornerRadius = new CornerRadius(ServicePreviewViewport.MobileCornerRadius);
        PhoneFrame.Padding = new Thickness(ServicePreviewViewport.MobilePadding);
        PhoneFrame.SetResourceReference(Border.BackgroundProperty, "UiPhoneBezelBg");
        PhoneFrame.SetResourceReference(Border.BorderBrushProperty, "UiPhoneOuterRim");
        PhoneFrame.Effect = new DropShadowEffect
        {
            BlurRadius = 28,
            ShadowDepth = 8,
            Opacity = 0.22,
            Direction = 270,
            Color = Colors.Black,
        };

        var innerWidth = layout.ContentWidth + ServicePreviewViewport.MobileInnerBorder * 2;
        var innerHeight = layout.ContentHeight + ServicePreviewViewport.MobileInnerBorder * 2;
        PhoneInner.Width = innerWidth;
        PhoneInner.Height = innerHeight;
        PhoneInner.BorderThickness = new Thickness(ServicePreviewViewport.MobileInnerBorder);
        PhoneInner.CornerRadius = new CornerRadius(ServicePreviewViewport.MobileInnerCornerRadius);
        PhoneInner.SetResourceReference(Border.BorderBrushProperty, "UiPhoneInnerRim");
        PhoneInner.SetResourceReference(Border.BackgroundProperty, "UiPhoneInnerRim");

        WebViewHost.Width = layout.ContentWidth;
        WebViewHost.Height = layout.ContentHeight;
        WebViewHost.HorizontalAlignment = HorizontalAlignment.Center;
        WebViewHost.VerticalAlignment = VerticalAlignment.Center;
        _manager?.ApplyHostSize(stretch: false, layout.ContentWidth, layout.ContentHeight);
        ApplyScreenClip();
    }

    void ApplyScreenClip()
    {
        if (WebViewHost is null || _applyingClip) return;
        _applyingClip = true;
        try
        {
            foreach (var child in WebViewHost.Children)
            {
                if (child is not WebView2 view) continue;
                ApplyScreenClipTo(view);
            }
        }
        finally
        {
            _applyingClip = false;
        }
    }

    void ApplyScreenClipTo(WebView2 view)
    {
        IntPtr hwnd;
        try { hwnd = view.Handle; }
        catch { return; }
        if (hwnd == IntPtr.Zero) return;

        if (!_mobileViewport || view.Visibility != Visibility.Visible)
        {
            NativeWindowRegion.Clear(hwnd);
            return;
        }

        var dpi = VisualTreeHelper.GetDpi(view);
        var width = view.ActualWidth > 0 ? view.ActualWidth : view.Width;
        var height = view.ActualHeight > 0 ? view.ActualHeight : view.Height;
        NativeWindowRegion.ApplyRounded(
            hwnd,
            width,
            height,
            ServicePreviewViewport.ScreenCornerRadius,
            dpi.DpiScaleX,
            dpi.DpiScaleY);
    }

    void OnNavigationStateChanged(object? sender, EventArgs e)
    {
        SyncChromeFromManager();
        ApplyScreenClip();
    }

    void OnManagerOpenExternal(object? sender, string url) => OpenExternalRequested?.Invoke(this, url);

    void BackToList_Click(object sender, RoutedEventArgs e) => BackToListRequested?.Invoke(this, EventArgs.Empty);

    void PlaceholderPrimary_Click(object sender, RoutedEventArgs e)
    {
        if (_placeholder == PlaceholderKind.RuntimeMissing)
        {
            RequestOpenExternal();
            return;
        }
        StartAndOpenRequested?.Invoke(this, EventArgs.Empty);
    }

    void RaiseChromeChanged() => ChromeChanged?.Invoke(this, EventArgs.Empty);

    enum PlaceholderKind
    {
        None,
        NotRunning,
        Starting,
        RuntimeMissing,
    }
}
