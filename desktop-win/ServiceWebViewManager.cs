using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace WorkflowBoard;

/// <summary>
/// Caches one WebView2 per service id, sharing a single CoreWebView2Environment
/// whose user-data folder lives under LocalAppData.
/// </summary>
public sealed class ServiceWebViewManager : IDisposable
{
    readonly Panel _host;
    readonly Dictionary<string, CachedPage> _pages = new(StringComparer.OrdinalIgnoreCase);
    readonly SemaphoreSlim _envGate = new(1, 1);
    CoreWebView2Environment? _environment;
    string? _environmentError;
    string? _desktopUserAgent;
    string? _touchEmulationHint;
    bool _mobileViewport;
    bool _hostStretch = true;
    double _hostWidth;
    double _hostHeight;
    bool _disposed;

    public const string MobileUserAgent =
        "Mozilla/5.0 (iPhone; CPU iPhone OS 17_4 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) CriOS/122.0.6261.89 Mobile/15E148 Safari/604.1";

    public ServiceWebViewManager(Panel host)
    {
        _host = host;
    }

    public string UserDataFolder { get; } = ServiceWebViewPaths.UserDataFolder();
    public string? EnvironmentError => _environmentError;
    public bool EnvironmentFailed => !string.IsNullOrEmpty(_environmentError);
    public string? ActiveServiceId { get; private set; }
    public bool IsMobileViewport => _mobileViewport;
    public string? TouchEmulationHint => _touchEmulationHint;

    public event EventHandler? NavigationStateChanged;
    public event EventHandler<string>? OpenExternalRequested;

    public CachedPage? ActivePage =>
        ActiveServiceId != null && _pages.TryGetValue(ActiveServiceId, out var page) ? page : null;

    public async Task<bool> EnsureEnvironmentAsync()
    {
        if (_disposed) return false;
        if (_environment != null) return true;

        await _envGate.WaitAsync().ConfigureAwait(true);
        try
        {
            if (_environment != null) return true;
            Directory.CreateDirectory(UserDataFolder);
            _environment = await CoreWebView2Environment.CreateAsync(userDataFolder: UserDataFolder)
                .ConfigureAwait(true);
            _environmentError = null;
            return true;
        }
        catch (Exception ex)
        {
            _environmentError = FriendlyEnvironmentError(ex);
            return false;
        }
        finally
        {
            _envGate.Release();
        }
    }

    public async Task<CachedPage?> ShowAsync(string serviceId, string initialUrl, bool navigateIfNew)
    {
        if (_disposed || string.IsNullOrWhiteSpace(serviceId) || string.IsNullOrWhiteSpace(initialUrl))
            return null;

        HideAll();
        ActiveServiceId = serviceId;

        if (_pages.TryGetValue(serviceId, out var existing))
        {
            existing.View.Visibility = Visibility.Visible;
            ApplyCanvasBackground(existing.View);
            ApplyHostSizeTo(existing.View);
            await ApplyViewportToPageAsync(existing).ConfigureAwait(true);
            RaiseNavigation();
            FocusActiveView();
            return existing;
        }

        if (!await EnsureEnvironmentAsync().ConfigureAwait(true))
            return null;

        var view = new WebView2
        {
            Visibility = Visibility.Visible,
            Focusable = true,
            DefaultBackgroundColor = CanvasColor(),
        };
        KeyboardNavigation.SetIsTabStop(view, true);
        ApplyHostSizeTo(view);
        _host.Children.Add(view);

        try
        {
            await view.EnsureCoreWebView2Async(_environment).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _host.Children.Remove(view);
            view.Dispose();
            _environmentError = FriendlyEnvironmentError(ex);
            return null;
        }

        var page = new CachedPage(serviceId, initialUrl, view);
        Wire(page);
        _pages[serviceId] = page;
        await ApplyViewportToPageAsync(page).ConfigureAwait(true);
        if (navigateIfNew)
            SafeNavigate(page, initialUrl);
        RaiseNavigation();
        FocusActiveView();
        return page;
    }

    public void ApplyCanvasBackground()
    {
        foreach (var page in _pages.Values)
            ApplyCanvasBackground(page.View);
    }

    public void ApplyHostSize(bool stretch, double width, double height)
    {
        _hostStretch = stretch;
        _hostWidth = width;
        _hostHeight = height;
        foreach (var page in _pages.Values)
        {
            ApplyHostSizeTo(page.View);
            if (_mobileViewport)
                _ = ApplyViewportToPageSafeAsync(page);
        }
    }

    public async Task SetMobileViewportAsync(bool mobile, bool reloadIfLoaded)
    {
        _mobileViewport = mobile;
        foreach (var page in _pages.Values)
            await ApplyViewportToPageAsync(page).ConfigureAwait(true);

        if (!reloadIfLoaded) return;
        var active = ActivePage;
        if (active?.View.CoreWebView2 is null) return;
        if (!HasNavigated(active)) return;
        Reload();
    }

    public void FocusActiveView()
    {
        var view = ActivePage?.View;
        if (view is null || view.Visibility != Visibility.Visible) return;
        view.Dispatcher.BeginInvoke(() =>
        {
            if (view.Visibility != Visibility.Visible) return;
            view.Focusable = true;
            KeyboardNavigation.SetIsTabStop(view, true);
            view.Focus();
            Keyboard.Focus(view);
        }, DispatcherPriority.Input);
    }

    public void HideAll()
    {
        foreach (var page in _pages.Values)
            page.View.Visibility = Visibility.Collapsed;
        ActiveServiceId = null;
    }

    public void HideActiveKeepAlive()
    {
        if (ActivePage is { } page)
            page.View.Visibility = Visibility.Collapsed;
        ActiveServiceId = null;
    }

    public void DisposeService(string serviceId)
    {
        if (!_pages.TryGetValue(serviceId, out var page)) return;
        _pages.Remove(serviceId);
        if (string.Equals(ActiveServiceId, serviceId, StringComparison.OrdinalIgnoreCase))
            ActiveServiceId = null;
        Unwire(page);
        _host.Children.Remove(page.View);
        try { page.View.Dispose(); } catch { /* already torn down */ }
        RaiseNavigation();
    }

    public void DisposeAll()
    {
        foreach (var id in _pages.Keys.ToList())
            DisposeService(id);
        ActiveServiceId = null;
    }

    public CoreWebView2Profile? TryGetProfile()
    {
        foreach (var page in _pages.Values)
        {
            var profile = page.View.CoreWebView2?.Profile;
            if (profile != null) return profile;
        }
        return null;
    }

    public async Task<bool> TryClearBrowsingDataAsync(bool includeCookiesAndLogin)
    {
        var profile = TryGetProfile();
        if (profile is null) return false;
        try
        {
            if (includeCookiesAndLogin)
            {
                await profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.AllProfile)
                    .ConfigureAwait(true);
            }
            else
            {
                await profile.ClearBrowsingDataAsync(
                        CoreWebView2BrowsingDataKinds.DiskCache
                        | CoreWebView2BrowsingDataKinds.CacheStorage)
                    .ConfigureAwait(true);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool CanGoBack => ActivePage?.View.CoreWebView2?.CanGoBack == true;
    public bool CanGoForward => ActivePage?.View.CoreWebView2?.CanGoForward == true;
    public string CurrentUrl =>
        ActivePage?.View.CoreWebView2?.Source
        ?? ActivePage?.View.Source?.ToString()
        ?? ActivePage?.InitialUrl
        ?? "";

    public void GoBack()
    {
        var core = ActivePage?.View.CoreWebView2;
        if (core?.CanGoBack == true) core.GoBack();
    }

    public void GoForward()
    {
        var core = ActivePage?.View.CoreWebView2;
        if (core?.CanGoForward == true) core.GoForward();
    }

    public void Reload()
    {
        try { ActivePage?.View.CoreWebView2?.Reload(); }
        catch { /* navigation can race with dispose */ }
    }

    public void ResetToInitial()
    {
        var page = ActivePage;
        if (page is null) return;
        var reset = ServicePageUrls.ResetUrl(page.InitialUrl);
        if (reset is null) return;
        SafeNavigate(page, reset);
    }

    public void NavigateActive(string url)
    {
        if (ActivePage is { } page)
            SafeNavigate(page, url);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DisposeAll();
        _envGate.Dispose();
    }

    void Wire(CachedPage page)
    {
        var core = page.View.CoreWebView2;
        if (core is null) return;
        core.Settings.AreDefaultContextMenusEnabled = true;
        core.Settings.AreDevToolsEnabled = true;
        core.Settings.AreDefaultScriptDialogsEnabled = true;
        core.Settings.IsScriptEnabled = true;
        core.Settings.IsWebMessageEnabled = true;
        core.Settings.IsStatusBarEnabled = false;
        CaptureDesktopUserAgent(core);
        core.NewWindowRequested += page.NewWindowHandler = (_, e) => OnNewWindowRequested(page, e);
        core.SourceChanged += page.SourceHandler = (_, _) => RaiseNavigation();
        core.HistoryChanged += page.HistoryHandler = (_, _) => RaiseNavigation();
        core.NavigationCompleted += page.CompletedHandler = (_, _) =>
        {
            RaiseNavigation();
            FocusActiveView();
        };
        page.View.NavigationStarting += page.StartingHandler = (_, _) => RaiseNavigation();
    }

    void Unwire(CachedPage page)
    {
        var core = page.View.CoreWebView2;
        if (core != null)
        {
            if (page.NewWindowHandler != null) core.NewWindowRequested -= page.NewWindowHandler;
            if (page.SourceHandler != null) core.SourceChanged -= page.SourceHandler;
            if (page.HistoryHandler != null) core.HistoryChanged -= page.HistoryHandler;
            if (page.CompletedHandler != null) core.NavigationCompleted -= page.CompletedHandler;
        }
        if (page.StartingHandler != null)
            page.View.NavigationStarting -= page.StartingHandler;
    }

    void OnNewWindowRequested(CachedPage page, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        var target = e.Uri ?? "";
        var current = page.View.CoreWebView2?.Source ?? page.InitialUrl;
        if (ServicePageUrls.ShouldNavigateInPlace(target, current, page.InitialUrl))
        {
            SafeNavigate(page, target);
            return;
        }

        if (!string.IsNullOrWhiteSpace(target))
            OpenExternalRequested?.Invoke(this, target);
    }

    static void SafeNavigate(CachedPage page, string url)
    {
        try
        {
            if (page.View.CoreWebView2 != null)
                page.View.CoreWebView2.Navigate(url);
            else
                page.View.Source = new Uri(url);
        }
        catch
        {
            // Bad URLs stay on the current document; the chrome still shows the last good address.
        }
    }

    async Task ApplyViewportToPageAsync(CachedPage page)
    {
        var core = page.View.CoreWebView2;
        if (core is null) return;

        CaptureDesktopUserAgent(core);
        try
        {
            core.Settings.UserAgent = _mobileViewport
                ? MobileUserAgent
                : (_desktopUserAgent ?? core.Settings.UserAgent);
        }
        catch (Exception ex)
        {
            _touchEmulationHint = "无法切换 User-Agent：" + FriendlyException(ex);
        }

        var width = ServicePreviewEmulation.ViewportPixels(_hostStretch ? page.View.ActualWidth : _hostWidth);
        var height = ServicePreviewEmulation.ViewportPixels(_hostStretch ? page.View.ActualHeight : _hostHeight);
        var calls = _mobileViewport
            ? ServicePreviewEmulation.EnableMobileCalls(width, height)
            : ServicePreviewEmulation.DisableMobileCalls();
        try
        {
            foreach (var call in calls)
            {
                if (_mobileViewport
                    && call.Method == ServicePreviewEmulation.DeviceMetricsOverride
                    && (width <= 0 || height <= 0))
                    continue;
                await core.CallDevToolsProtocolMethodAsync(call.Method, call.ParametersJson)
                    .ConfigureAwait(true);
            }
            if (_mobileViewport)
                _touchEmulationHint = null;
        }
        catch (Exception ex)
        {
            _touchEmulationHint = _mobileViewport
                ? "当前 WebView2 不支持触控仿真，已仅切换移动端 User-Agent。" + FriendlyException(ex)
                : "无法关闭触控仿真：" + FriendlyException(ex);
        }
    }

    void CaptureDesktopUserAgent(CoreWebView2 core)
    {
        if (!string.IsNullOrEmpty(_desktopUserAgent)) return;
        try
        {
            var current = core.Settings.UserAgent;
            if (!string.IsNullOrWhiteSpace(current))
                _desktopUserAgent = current;
        }
        catch
        {
            // Keep going; restore will fall back to the live setting.
        }
    }

    void ApplyHostSizeTo(WebView2 view)
    {
        if (_hostStretch)
        {
            view.ClearValue(FrameworkElement.WidthProperty);
            view.ClearValue(FrameworkElement.HeightProperty);
            view.HorizontalAlignment = HorizontalAlignment.Stretch;
            view.VerticalAlignment = VerticalAlignment.Stretch;
            return;
        }

        view.Width = _hostWidth;
        view.Height = _hostHeight;
        view.HorizontalAlignment = HorizontalAlignment.Center;
        view.VerticalAlignment = VerticalAlignment.Center;
    }

    async Task ApplyViewportToPageSafeAsync(CachedPage page)
    {
        try { await ApplyViewportToPageAsync(page).ConfigureAwait(true); }
        catch { /* size-driven metrics refresh must not break layout */ }
    }

    static bool HasNavigated(CachedPage page)
    {
        var source = page.View.CoreWebView2?.Source ?? page.View.Source?.ToString();
        return !string.IsNullOrWhiteSpace(source)
            && !string.Equals(source, "about:blank", StringComparison.OrdinalIgnoreCase);
    }

    static string FriendlyException(Exception ex)
    {
        var message = (ex.Message ?? "").Replace('\n', ' ').Replace('\r', ' ').Trim();
        return string.IsNullOrEmpty(message) ? "" : " " + message;
    }

    void RaiseNavigation() => NavigationStateChanged?.Invoke(this, EventArgs.Empty);

    static void ApplyCanvasBackground(WebView2 view) => view.DefaultBackgroundColor = CanvasColor();

    static System.Drawing.Color CanvasColor()
    {
        var (a, r, g, b) = ServiceWebViewAppearance.CanvasArgb(ThemeManager.IsDark);
        return System.Drawing.Color.FromArgb(a, r, g, b);
    }

    static string FriendlyEnvironmentError(Exception ex)
    {
        if (ex is WebView2RuntimeNotFoundException)
            return "本机未安装 Microsoft Edge WebView2 Runtime，无法在软件内打开页面。";
        var message = (ex.Message ?? "").Replace('\n', ' ').Replace('\r', ' ');
        if (message.Contains("WebView2", StringComparison.OrdinalIgnoreCase)
            || message.Contains("Couldn't find", StringComparison.OrdinalIgnoreCase))
            return "无法初始化 WebView2：" + message;
        return "WebView2 初始化失败：" + message;
    }

    public sealed class CachedPage
    {
        public CachedPage(string serviceId, string initialUrl, WebView2 view)
        {
            ServiceId = serviceId;
            InitialUrl = initialUrl;
            View = view;
        }

        public string ServiceId { get; }
        public string InitialUrl { get; }
        public WebView2 View { get; }
        internal EventHandler<CoreWebView2NewWindowRequestedEventArgs>? NewWindowHandler;
        internal EventHandler<CoreWebView2SourceChangedEventArgs>? SourceHandler;
        internal EventHandler<object>? HistoryHandler;
        internal EventHandler<CoreWebView2NavigationCompletedEventArgs>? CompletedHandler;
        internal EventHandler<CoreWebView2NavigationStartingEventArgs>? StartingHandler;
    }
}
