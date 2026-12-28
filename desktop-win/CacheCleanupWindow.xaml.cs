using System.IO;
using System.Windows;
using System.Windows.Controls;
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
    readonly string _logsDir;
    readonly string _webViewRoot;
    readonly ServiceWebViewManager _webViews;
    bool _busy;
    bool _scanned;
    long _logBytes;
    int _logFiles;
    long _webCacheBytes;
    int _webCacheFiles;
    long _webTotalBytes;
    int _webTotalFiles;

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
            _webCacheFiles = web.Cache.FileCount;
            _webTotalBytes = web.Total.TotalBytes;
            _webTotalFiles = web.Total.FileCount;
            _scanned = true;

            LogsPathText.Text = string.IsNullOrEmpty(_logsDir) ? "（未找到日志目录）" : _logsDir;
            LogsSizeText.Text = CacheStorageService.FormatSize(_logBytes) + " · " + _logFiles + " 个文件";
            WebViewPathText.Text = string.IsNullOrEmpty(_webViewRoot) ? "（未找到 WebView2 目录）" : _webViewRoot;
            WebViewSizeText.Text = "缓存 " + CacheStorageService.FormatSize(_webCacheBytes)
                + " · " + _webCacheFiles + " 个文件"
                + " · 目录合计 " + CacheStorageService.FormatSize(_webTotalBytes)
                + " · " + _webTotalFiles + " 个文件";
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
                summary += "；" + locked + " 个运行中服务日志已安全跳过";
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
        && StatusText != null
        && StatusCapsule != null;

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

    void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled) return;
        var scroll = FindVisualChildren<ScrollViewer>(this).FirstOrDefault();
        if (scroll is null || scroll.IsMouseOver) return;
        scroll.ScrollToVerticalOffset(scroll.VerticalOffset - e.Delta);
        e.Handled = true;
    }

    void SetStatus(string text, bool error = false)
    {
        if (StatusText is null || StatusCapsule is null) return;
        StatusText.Text = text;
        StatusCapsule.Background = (Brush)FindResource(error ? "UiDangerSoft" : "UiTonal");
        StatusText.Foreground = (Brush)FindResource(error ? "UiDanger" : "UiTextMuted");
    }

    void OnThemeChanged() => ThemeManager.ApplyChrome(new WindowInteropHelper(this).Handle);

    static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is null) yield break;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in FindVisualChildren<T>(child))
                yield return nested;
        }
    }
}
