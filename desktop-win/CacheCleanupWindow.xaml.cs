using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using WorkflowBoard.Core.Services;
using WorkflowBoard.Core.Storage;

namespace WorkflowBoard;

/// <summary>
/// Previews local disk cache usage, then clears only the items the user confirms.
/// Secrets, settings, board memory, and running services are left untouched.
/// </summary>
public partial class CacheCleanupWindow : Window
{
    const string IdleStatus = "仅清理磁盘，不动密钥、配置与内存 Issue 状态";

    readonly string _logsDir;
    readonly string _webViewRoot;
    readonly ServiceWebViewManager _webViews;
    bool _busy;
    bool _scanned;
    long _logBytes;
    int _logFiles;
    long _webCacheBytes;
    long _webTotalBytes;

    public bool ClosedEmbeddedPages { get; private set; }

    public CacheCleanupWindow(
        string servicesRoot,
        string webViewRoot,
        ServiceWebViewManager webViews)
    {
        InitializeComponent();
        _logsDir = Path.Combine(servicesRoot ?? "", "logs");
        _webViewRoot = webViewRoot ?? "";
        _webViews = webViews;
        SourceInitialized += (_, _) => ThemeManager.ApplyChrome(new WindowInteropHelper(this).Handle);
        AppIcon.Apply(this);
        ThemeManager.Changed += OnThemeChanged;
        Closed += (_, _) => ThemeManager.Changed -= OnThemeChanged;
        Loaded += (_, _) => Rescan();
    }

    void Rescan_Click(object sender, RoutedEventArgs e) => Rescan();

    void Rescan()
    {
        if (!ControlsReady()) return;
        try
        {
            var logs = CacheStorageService.MeasureServiceLogs(_logsDir);
            var web = CacheStorageService.MeasureWebView(_webViewRoot);
            _logBytes = logs.TotalBytes;
            _logFiles = logs.FileCount;
            _webCacheBytes = web.Cache.TotalBytes;
            _webTotalBytes = web.Total.TotalBytes;
            _scanned = true;

            var logsPath = string.IsNullOrEmpty(_logsDir) ? "（未找到日志目录）" : _logsDir;
            LogsPathText.Text = logsPath;
            LogsPathText.ToolTip = logsPath;
            LogsSizeText.Text = CacheStorageService.FormatSize(_logBytes) + " · " + _logFiles + " 个文件";

            var webPath = string.IsNullOrEmpty(_webViewRoot) ? "（未找到 WebView2 目录）" : _webViewRoot;
            WebViewPathText.Text = webPath;
            WebViewPathText.ToolTip = webPath;
            WebViewSizeText.Text = "缓存 " + CacheStorageService.FormatSize(_webCacheBytes)
                + "（目录共 " + CacheStorageService.FormatSize(_webTotalBytes) + "）";
            UpdateSelectionUi();
        }
        catch
        {
            SetStatus("无法扫描当前磁盘占用", error: true);
        }
    }

    async void Clean_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !ControlsReady()) return;
        if (!CacheCleanupSelection.CanConfirm(LogsCheck.IsChecked == true, WebViewCheck.IsChecked == true))
            return;

        _busy = true;
        CleanButton.IsEnabled = false;
        try
        {
            var before = CurrentEstimate();
            var locked = 0;

            if (LogsCheck.IsChecked == true)
            {
                var cleared = LogRetention.ClearLogs(_logsDir);
                locked += cleared.LockedCount;
            }

            if (WebViewCheck.IsChecked == true)
            {
                var clearLogin = CookiesCheck.IsChecked == true;
                var usedProfile = await _webViews.TryClearBrowsingDataAsync(clearLogin).ConfigureAwait(true);
                if (clearLogin)
                {
                    _webViews.DisposeAll();
                    ClosedEmbeddedPages = true;
                    if (!usedProfile)
                        CacheStorageService.ClearWebViewProfileData(_webViewRoot);
                }
                else if (!usedProfile)
                {
                    CacheStorageService.ClearWebViewDiskCache(_webViewRoot);
                }
            }

            Rescan();
            var after = CurrentEstimate();
            var freed = Math.Max(0, before - after);
            var summary = "已释放 " + CacheStorageService.FormatSize(freed);
            if (locked > 0)
                summary += "（跳过 " + locked + " 个占用文件）";
            SetStatus(summary);
        }
        catch
        {
            SetStatus("清理未完成，已跳过无法访问的文件", error: true);
        }
        finally
        {
            _busy = false;
            UpdateSelectionUi();
        }
    }

    void Selection_Changed(object sender, RoutedEventArgs e)
    {
        if (!ControlsReady()) return;

        var webEnabled = WebViewCheck.IsChecked == true;
        CookiesCheck.IsEnabled = webEnabled;
        if (!webEnabled && CookiesCheck.IsChecked == true)
            CookiesCheck.IsChecked = false;

        UpdateSelectionUi();
    }

    void UpdateSelectionUi()
    {
        if (!ControlsReady()) return;

        var logsSelected = LogsCheck.IsChecked == true;
        var webSelected = WebViewCheck.IsChecked == true;
        var cookiesSelected = webSelected && CookiesCheck.IsChecked == true;
        var estimate = CacheCleanupSelection.EstimateBytes(
            logsSelected, webSelected, cookiesSelected,
            _logBytes, _webCacheBytes, _webTotalBytes);

        TotalSizeText.Text = _scanned ? CacheStorageService.FormatSize(estimate) : "—";
        CleanButton.IsEnabled = !_busy && _scanned && CacheCleanupSelection.CanConfirm(logsSelected, webSelected);
    }

    bool ControlsReady() =>
        LogsCheck != null
        && WebViewCheck != null
        && CookiesCheck != null
        && LogsPathText != null
        && LogsSizeText != null
        && WebViewPathText != null
        && WebViewSizeText != null
        && TotalSizeText != null
        && CleanButton != null
        && StatusText != null;

    long CurrentEstimate() =>
        CacheCleanupSelection.EstimateBytes(
            LogsCheck.IsChecked == true,
            WebViewCheck.IsChecked == true,
            WebViewCheck.IsChecked == true && CookiesCheck.IsChecked == true,
            _logBytes, _webCacheBytes, _webTotalBytes);

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed) return;
        try { DragMove(); }
        catch (InvalidOperationException) { }
    }

    void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    void SetStatus(string text, bool error = false)
    {
        if (StatusText is null) return;
        StatusText.Text = string.IsNullOrEmpty(text) ? IdleStatus : text;
        StatusText.ToolTip = StatusText.Text;
        StatusText.Foreground = (Brush)FindResource(error ? "UiDanger" : "UiTextMuted");
    }

    void OnThemeChanged() => ThemeManager.ApplyChrome(new WindowInteropHelper(this).Handle);
}
