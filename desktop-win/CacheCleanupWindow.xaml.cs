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
/// Shows local cache usage and clears selected items without touching secrets, config, or running services.
/// </summary>
public partial class CacheCleanupWindow : Window
{
    readonly string _logsDir;
    readonly string _webViewRoot;
    readonly ServiceWebViewManager _webViews;
    readonly Func<Task> _clearBoardAndRefresh;
    bool _busy;

    public bool ClosedEmbeddedPages { get; private set; }

    public CacheCleanupWindow(
        string servicesRoot,
        string webViewRoot,
        ServiceWebViewManager webViews,
        Func<Task> clearBoardAndRefresh)
    {
        InitializeComponent();
        _logsDir = Path.Combine(servicesRoot ?? "", "logs");
        _webViewRoot = webViewRoot ?? "";
        _webViews = webViews;
        _clearBoardAndRefresh = clearBoardAndRefresh;
        SourceInitialized += (_, _) => ThemeManager.ApplyChrome(new WindowInteropHelper(this).Handle);
        AppIcon.Apply(this);
        ThemeManager.Changed += OnThemeChanged;
        Closed += (_, _) => ThemeManager.Changed -= OnThemeChanged;
        Loaded += (_, _) => Recount();
        WebViewCheck_Changed(this, new RoutedEventArgs());
    }

    void Recount_Click(object sender, RoutedEventArgs e) => Recount();

    void Recount()
    {
        try
        {
            var logs = CacheStorageService.MeasureServiceLogs(_logsDir);
            var web = CacheStorageService.MeasureWebView(_webViewRoot);
            LogsSizeText.Text = CacheStorageService.FormatSize(logs.TotalBytes) + " · " + logs.FileCount + " 个文件";
            WebViewSizeText.Text = "缓存 " + CacheStorageService.FormatSize(web.Cache.TotalBytes)
                + " · 目录合计 " + CacheStorageService.FormatSize(web.Total.TotalBytes);
            var total = logs.TotalBytes + web.Cache.TotalBytes;
            TotalSizeText.Text = CacheStorageService.FormatSize(total);
        }
        catch
        {
            SetStatus("无法统计当前占用", error: true);
        }
    }

    async void Clean_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        CleanButton.IsEnabled = false;
        try
        {
            var beforeLogs = CacheStorageService.MeasureServiceLogs(_logsDir).TotalBytes;
            var beforeWeb = CacheStorageService.MeasureWebView(_webViewRoot);
            var before = beforeLogs + beforeWeb.Cache.TotalBytes
                + (CookiesCheck.IsChecked == true ? Math.Max(0, beforeWeb.Total.TotalBytes - beforeWeb.Cache.TotalBytes) : 0);

            var locked = 0;
            var notes = new List<string>();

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

            if (BoardCheck.IsChecked == true)
            {
                try { await _clearBoardAndRefresh().ConfigureAwait(true); }
                catch { notes.Add("看板刷新未完成"); }
            }

            Recount();
            var afterLogs = CacheStorageService.MeasureServiceLogs(_logsDir).TotalBytes;
            var afterWeb = CacheStorageService.MeasureWebView(_webViewRoot);
            var after = afterLogs + afterWeb.Cache.TotalBytes
                + (CookiesCheck.IsChecked == true ? Math.Max(0, afterWeb.Total.TotalBytes - afterWeb.Cache.TotalBytes) : 0);
            var freed = Math.Max(0, before - after);
            var summary = "已释放 " + CacheStorageService.FormatSize(freed);
            if (locked > 0)
                summary += "；" + locked + " 个运行中服务日志已安全跳过";
            if (notes.Count > 0)
                summary += "；" + string.Join("，", notes);
            SetStatus(summary);
        }
        catch
        {
            SetStatus("清理未完成，已跳过无法访问的文件", error: true);
        }
        finally
        {
            CleanButton.IsEnabled = true;
            _busy = false;
        }
    }

    void WebViewCheck_Changed(object sender, RoutedEventArgs e)
    {
        var enabled = WebViewCheck.IsChecked == true;
        CookiesCheck.IsEnabled = enabled;
        if (!enabled) CookiesCheck.IsChecked = false;
    }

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
