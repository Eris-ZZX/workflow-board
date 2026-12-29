using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Navigation;
using System.Windows.Threading;
using WorkflowBoard.Core.Secrets;
using WorkflowBoard.Core.Services;

namespace WorkflowBoard;

public partial class MainWindow : Window
{
    readonly AppHost _host;
    readonly Action _hideToTray;
    readonly Action _openRepos;
    readonly Action _openSecrets;
    readonly Func<bool, Task> _refreshAll;
    readonly ShellViewModel _vm = new();
    readonly DispatcherTimer _serviceTimer;
    readonly DispatcherTimer _logTimer;
    readonly CancellationTokenSource _cts = new();
    readonly ServiceWebViewManager _webViews;

    bool _allowClose;
    bool _waitingToOpenPage;
    bool _reloadPreviewWhenRunning;
    ServicePreviewOperation _previewOperation;
    string _previewKind = "stopped";
    int _pageOpenGate;
    int _serviceGate;
    int _logGate;
    string _lastLogKey = "";
    long _lastLogLength = -1;
    readonly List<string> _renderedLog = new();
    bool _programmaticLogScroll;
    bool _motionReady;
    bool _mainHiddenOnce;
    bool _motionShowBoard = true;
    bool _motionShowPage;
    string? _motionColumn;
    string? _motionTypeFilter;
    bool _motionGroup;
    string? _motionIssueId;
    string? _motionServiceKey;
    static readonly Regex LogTimestamp = new(
        @"^\d{4}-\d{2}-\d{2}[ T]\d{2}:\d{2}:\d{2}(?:\.\d+)?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public MainWindow(AppHost host, Action hideToTray, Action openRepos, Action openSecrets, Func<bool, Task> refreshAll)
    {
        InitializeComponent();
        _host = host;
        _hideToTray = hideToTray;
        _openRepos = openRepos;
        _openSecrets = openSecrets;
        _refreshAll = refreshAll;
        DataContext = _vm;
        _vm.ServicesHint = _host.ServicesHint;
        _webViews = new ServiceWebViewManager(ServicePageHost.WebViewPanel);
        ServicePageHost.Attach(_webViews);
        ServicePageHost.BackToListRequested += (_, _) => ReturnToServiceList(keepAlive: true);
        ServicePageHost.ClosePageRequested += (_, _) => ReturnToServiceList(keepAlive: false);
        ServicePageHost.OpenExternalRequested += (_, url) => OpenUrl(url);
        ServicePageHost.StartAndOpenRequested += (_, _) => StartAndOpenCurrentPage();
        ServicePageHost.ChromeChanged += (_, _) => SyncPageChrome();

        _serviceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _serviceTimer.Tick += (_, _) => RefreshServices();
        _logTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        _logTimer.Tick += (_, _) => RefreshLog();

        Loaded += async (_, _) =>
        {
            CaptureMotionBaseline();
            _motionReady = true;
            PlayMainPaneEnter();
            _serviceTimer.Start();
            _logTimer.Start();
            await RefreshAsync(force: true);
        };
        Closing += OnClosing;
        Closed += (_, _) => DisposeWebViews();
        IsVisibleChanged += (_, _) =>
        {
            SyncWebViewSurface();
            if (!IsVisible)
            {
                _mainHiddenOnce = true;
                return;
            }
            if (_mainHiddenOnce)
                PlayMainPaneEnter();
        };
        Activated += (_, _) => FocusServicePageIfNeeded();
        StateChanged += (_, _) => SyncCaptionState();
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            ThemeManager.ApplyChrome(hwnd);
            WindowChromeHelper.AttachWorkAreaMaximize(this);
        };
        AppIcon.Apply(this);
        SyncCaptionState();
        ThemeManager.Changed += OnThemeChanged;
        Closed += (_, _) => ThemeManager.Changed -= OnThemeChanged;
        SyncChrome();
        SyncThemeIcon();
        LogBox.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(LogBox_ScrollChanged));
        LogBox.PreviewMouseWheel += LogBox_PreviewMouseWheel;
        IssueBodyBox.PreviewMouseWheel += IssueBodyBox_PreviewMouseWheel;
        IssueBodyBox.AddHandler(Hyperlink.RequestNavigateEvent, new RequestNavigateEventHandler(IssueBody_RequestNavigate));
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ShellViewModel.SelectedIssue) or nameof(ShellViewModel.HasDetailBody))
                RenderIssueBody();
            HandleMotion(e.PropertyName);
        };
        ClipRounded(ServiceListClip);
        ClipRounded(LogCardClip);
        ClipRounded(IssueListClip);
        ClipRounded(IssueDetailClip);
        RenderIssueBody();
    }

    void CaptureMotionBaseline()
    {
        _motionShowBoard = _vm.ShowBoard;
        _motionShowPage = _vm.ShowPageChrome;
        _motionColumn = _vm.SelectedColumnKey;
        _motionTypeFilter = _vm.TypeFilter;
        _motionGroup = _vm.GroupByType;
        _motionIssueId = _vm.SelectedIssue?.Id;
        _motionServiceKey = _vm.SelectedServiceKey;
    }

    void HandleMotion(string? propertyName)
    {
        if (!_motionReady || string.IsNullOrEmpty(propertyName)) return;

        if (propertyName == nameof(ShellViewModel.ShowBoard) && _vm.ShowBoard != _motionShowBoard)
        {
            _motionShowBoard = _vm.ShowBoard;
            UiMotionPlayer.PlayEnter(_vm.ShowBoard ? BoardPane : ServicesPane, UiMotionKind.View);
        }
        else if (propertyName == nameof(ShellViewModel.ShowPageChrome) && _vm.ShowPageChrome != _motionShowPage)
        {
            _motionShowPage = _vm.ShowPageChrome;
            if (!_vm.ShowPageChrome)
                UiMotionPlayer.PlayEnter(ServicesPane, UiMotionKind.View);
            else
                FocusServicePageIfNeeded();
        }
        else if (propertyName == nameof(ShellViewModel.SelectedColumnKey)
                 && !string.Equals(_vm.SelectedColumnKey, _motionColumn, StringComparison.Ordinal))
        {
            _motionColumn = _vm.SelectedColumnKey;
            UiMotionPlayer.PlayEnter(IssueListPane, UiMotionKind.List);
        }
        else if (propertyName == nameof(ShellViewModel.TypeFilter)
                 && !string.Equals(_vm.TypeFilter, _motionTypeFilter, StringComparison.Ordinal))
        {
            _motionTypeFilter = _vm.TypeFilter;
            UiMotionPlayer.PlayEnter(IssueListPane, UiMotionKind.List);
        }
        else if (propertyName == nameof(ShellViewModel.GroupByType) && _vm.GroupByType != _motionGroup)
        {
            _motionGroup = _vm.GroupByType;
            UiMotionPlayer.PlayEnter(IssueListPane, UiMotionKind.List);
        }
        else if (propertyName == nameof(ShellViewModel.SelectedIssue)
                 && !string.Equals(_vm.SelectedIssue?.Id, _motionIssueId, StringComparison.Ordinal))
        {
            _motionIssueId = _vm.SelectedIssue?.Id;
            UiMotionPlayer.PlayEnter(IssueDetailPane, UiMotionKind.Detail);
        }
        else if (propertyName == nameof(ShellViewModel.SelectedServiceKey)
                 && !string.Equals(_vm.SelectedServiceKey, _motionServiceKey, StringComparison.OrdinalIgnoreCase))
        {
            _motionServiceKey = _vm.SelectedServiceKey;
            UiMotionPlayer.PlayEnter(LogPane, UiMotionKind.Log);
        }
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

    void OnThemeChanged()
    {
        _vm.RefreshTheme();
        RecolorLogDocument();
        RenderIssueBody();
        SyncChrome();
        SyncThemeIcon();
        ThemeManager.ApplyChrome(new WindowInteropHelper(this).Handle);
        _webViews.ApplyCanvasBackground();
    }

    void PlayMainPaneEnter()
    {
        if (_vm.ShowPageChrome)
        {
            FocusServicePageIfNeeded();
            return;
        }
        UiMotionPlayer.PlayEnter(_vm.ShowBoard ? BoardPane : ServicesPane, UiMotionKind.View);
    }

    void FocusServicePageIfNeeded()
    {
        if (!_vm.ShowServicePage || !IsVisible) return;
        _webViews.FocusActiveView();
    }

    void SyncCaptionState()
    {
        WindowChromeHelper.ApplyMaximizedPadding(ChromeRoot, WindowState);
        var maximized = WindowState == WindowState.Maximized;
        MaxIcon.Visibility = maximized ? Visibility.Collapsed : Visibility.Visible;
        RestoreIcon.Visibility = maximized ? Visibility.Visible : Visibility.Collapsed;
    }

    void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    void CaptionClose_Click(object sender, RoutedEventArgs e) => Close();

    void SyncThemeIcon()
    {
        ThemeMoonIcon.Visibility = ThemeManager.IsDark ? Visibility.Collapsed : Visibility.Visible;
        ThemeSunIcon.Visibility = ThemeManager.IsDark ? Visibility.Visible : Visibility.Collapsed;
    }

    internal ShellViewModel ViewModel => _vm;

    internal void AllowClose() => _allowClose = true;

    internal void ShowBoardTab()
    {
        _vm.ShowBoard = true;
        SyncChrome();
        SyncWebViewSurface();
    }

    internal void ShowBoardColumn(string columnKey)
    {
        _vm.SelectColumn(columnKey);
        SyncChrome();
    }

    internal void ShowServicesTab()
    {
        _vm.ShowBoard = false;
        SyncChrome();
        RefreshServices();
        SyncWebViewSurface();
        if (_vm.ShowServicePage)
            _ = ResumeServicePageAsync();
    }

    void SyncChrome()
    {
        BoardTabButton.Style = (Style)FindResource(_vm.ShowBoard ? "UiSegTabSelected" : "UiSegTab");
        ServicesTabButton.Style = (Style)FindResource(_vm.ShowServices ? "UiSegTabSelected" : "UiSegTab");
        FilterAllButton.Style = (Style)FindResource(_vm.FilterAll ? "UiSideFilterSelected" : "UiSideFilter");
        FilterRunningButton.Style = (Style)FindResource(_vm.FilterRunning ? "UiSideFilterSelected" : "UiSideFilter");
        FilterStartingButton.Style = (Style)FindResource(_vm.FilterStarting ? "UiSideFilterSelected" : "UiSideFilter");
        FilterStoppedButton.Style = (Style)FindResource(_vm.FilterStopped ? "UiSideFilterSelected" : "UiSideFilter");
        FilterErrorButton.Style = (Style)FindResource(_vm.FilterError ? "UiSideFilterSelected" : "UiSideFilter");
        FollowLogButton.Style = (Style)FindResource(_vm.FollowLog ? "UiLogActionOn" : "UiLogAction");
        SyncPageChrome();
    }

    void SyncPageChrome()
    {
        if (!_vm.ShowPageChrome) return;
        PageServiceNameText.Text = ServicePageHost.ServiceName;
        PagePortBadgeText.Text = ServicePageHost.Port > 0 ? ":" + ServicePageHost.Port : "";
        PagePortBadge.Visibility = ServicePageHost.Port > 0 ? Visibility.Visible : Visibility.Collapsed;
        var url = ServicePageHost.CurrentUrl;
        PageUrlText.Text = url;
        PageUrlText.ToolTip = url;
        PageUrlChip.ToolTip = url;
        PageBackButton.IsEnabled = ServicePageHost.CanGoBack;
        PageForwardButton.IsEnabled = ServicePageHost.CanGoForward;
        PageReloadButton.IsEnabled = ServicePageHost.NavReady;
        PageResetButton.IsEnabled = ServicePageHost.NavReady;
        SyncPreviewControls();
        SyncViewportButton();
    }

    void SyncPreviewControls()
    {
        var card = CurrentPageCard();
        var kind = card?.KindKey ?? _previewKind;
        var ui = ServicePreviewControlState.Compute(kind, _previewOperation);
        var showStopIcon = ui.PrimaryIsStop
            || _previewOperation is ServicePreviewOperation.Stopping or ServicePreviewOperation.Restarting
            || (card?.KindKey == "running" && !ui.PrimaryEnabled);
        PageStartStopButton.Style = (Style)FindResource(showStopIcon ? "UiSvcStopButton" : "UiSvcStartButton");
        PageStartIcon.Visibility = showStopIcon ? Visibility.Collapsed : Visibility.Visible;
        PageStopIcon.Visibility = showStopIcon ? Visibility.Visible : Visibility.Collapsed;
        PageStartStopButton.IsEnabled = ui.PrimaryEnabled;
        PageStartStopButton.ToolTip = ui.PrimaryTip;
        PageRestartButton.IsEnabled = ui.RestartEnabled;
        PageRestartButton.ToolTip = ui.RestartTip;
        PageServiceDot.Fill = ui.Dot switch
        {
            ServicePreviewDotKind.Running => ThemeBrushes.SvcDotRunning,
            ServicePreviewDotKind.Transition => ThemeBrushes.SvcDotStarting,
            _ => ThemeBrushes.SvcDotStopped,
        };
        PageServiceDot.ToolTip = ui.Dot switch
        {
            ServicePreviewDotKind.Running => "运行中",
            ServicePreviewDotKind.Transition => ui.PrimaryLabel,
            _ => "已停止",
        };
    }

    void SyncViewportButton()
    {
        var mobile = _webViews.IsMobileViewport;
        PageViewportButton.Style = (Style)FindResource(mobile ? "UiPageNavButtonOn" : "UiPageNavButton");
        var hint = _webViews.TouchEmulationHint;
        PageViewportButton.ToolTip = mobile
            ? (string.IsNullOrWhiteSpace(hint) ? "切回桌面视图" : "切回桌面视图 · " + hint)
            : "切换到移动端视图 (390px)";
    }

    void PageBackToList_Click(object sender, RoutedEventArgs e) => ReturnToServiceList(keepAlive: true);
    void PageClose_Click(object sender, RoutedEventArgs e) => ServicePageHost.RequestClosePage();
    void PageOpenExternal_Click(object sender, RoutedEventArgs e) => ServicePageHost.RequestOpenExternal();
    void PageGoBack_Click(object sender, RoutedEventArgs e) => ServicePageHost.GoBack();
    void PageGoForward_Click(object sender, RoutedEventArgs e) => ServicePageHost.GoForward();
    void PageReload_Click(object sender, RoutedEventArgs e) => ServicePageHost.Reload();
    void PageReset_Click(object sender, RoutedEventArgs e) => ServicePageHost.ResetToInitial();

    void PageStartStop_Click(object sender, RoutedEventArgs e)
    {
        var card = CurrentPageCard();
        if (card is null) return;
        var ui = ServicePreviewControlState.Compute(card.KindKey, _previewOperation);
        if (!ui.PrimaryEnabled) return;

        if (ui.PrimaryIsStop)
        {
            _previewOperation = ServicePreviewOperation.Stopping;
            _waitingToOpenPage = false;
            _reloadPreviewWhenRunning = false;
            SyncPreviewControls();
            _host.Services.StopWithDependents(card.Key);
            RefreshServices();
            return;
        }

        BeginPreviewStart(card, restart: false);
    }

    void PageRestart_Click(object sender, RoutedEventArgs e)
    {
        var card = CurrentPageCard();
        if (card is null) return;
        var ui = ServicePreviewControlState.Compute(card.KindKey, _previewOperation);
        if (!ui.RestartEnabled) return;
        BeginPreviewStart(card, restart: true);
    }

    async void PageViewport_Click(object sender, RoutedEventArgs e)
    {
        var next = !_webViews.IsMobileViewport;
        ServicePageHost.SetMobileViewport(next);
        var running = CurrentPageCard()?.KindKey == "running";
        await _webViews.SetMobileViewportAsync(next, reloadIfLoaded: running).ConfigureAwait(true);
        SyncViewportButton();
    }

    void BeginPreviewStart(ServiceCardVm card, bool restart)
    {
        _previewOperation = restart ? ServicePreviewOperation.Restarting : ServicePreviewOperation.Starting;
        _waitingToOpenPage = true;
        _reloadPreviewWhenRunning = true;
        SyncPreviewControls();
        if (restart) _host.Services.RestartWithDeps(card.Key);
        else _host.Services.StartWithDeps(card.Key);
        RefreshServices();
        if (_vm.ShowServicePage)
            ServicePageHost.ShowNotRunning(card.Name, card.Port, starting: true);
    }

    internal void OpenRepoPicker()
    {
        WithWebViewHidden(() =>
        {
            var win = new RepoPickerWindow(_host.Board, async () => await RefreshAsync(true)) { Owner = this };
            win.ShowDialog();
        });
    }

    internal void OpenSecrets()
    {
        WithWebViewHidden(() =>
        {
            var win = new SecretsWindow(_host.Secrets, () =>
            {
                _host.Secrets.ClearCache();
                _host.Spend.ClearCache();
                _host.Gateway.ClearCache();
            }) { Owner = this };
            win.ShowDialog();
            _ = RefreshAsync(true);
        });
    }

    internal void OpenCacheCleanup()
    {
        WithWebViewHidden(() =>
        {
            var win = new CacheCleanupWindow(
                _host.ServicesRoot,
                _webViews.UserDataFolder,
                _webViews) { Owner = this };
            win.ShowDialog();
            if (win.ClosedEmbeddedPages && _vm.ShowServicePage)
                ReturnToServiceList(keepAlive: false);
        });
    }

    internal async Task RefreshAsync(bool force)
    {
        try
        {
            _host.Board.Reload();
            var board = await _host.Board.GetBoardAsync(force, _cts.Token);
            _vm.ApplyBoard(board);
            RenderIssueBody();
        }
        catch (Exception ex)
        {
            _vm.ApplyBoardFailure(SafeMessage(ex));
        }

        try
        {
            var spend = await _host.Spend.GetAsync(force: force, ct: _cts.Token);
            if (spend.Ok) _vm.ApplySpend(spend);
            else _vm.ApplySpendFailure(spend.Error ?? "花费拉取失败", spend.Code);
        }
        catch (Exception ex)
        {
            _vm.ApplySpendFailure(SafeMessage(ex), null);
        }

        try
        {
            var gw = await _host.Gateway.GetAsync(force: force, ct: _cts.Token);
            _vm.ApplyGateway(gw);
        }
        catch (Exception ex)
        {
            _vm.ApplyGatewayFailure(SafeMessage(ex));
        }

        RefreshServices();
    }

    void RefreshServices()
    {
        if (Interlocked.CompareExchange(ref _serviceGate, 1, 0) != 0) return;
        try
        {
            var hint = _host.ServicesLocation.Exists
                ? _host.Services.LastError
                : _host.ServicesHint;
            var defs = _host.Services.Load();
            var infos = _host.Services.Snapshot();
            _vm.ApplyServices(defs, infos, hint);
            SyncOpenServicePage();
        }
        catch (Exception ex)
        {
            _vm.ServicesHint = "服务探测失败：" + SafeMessage(ex);
        }
        finally
        {
            Interlocked.Exchange(ref _serviceGate, 0);
        }
    }

    void RefreshLog()
    {
        if (Interlocked.CompareExchange(ref _logGate, 1, 0) != 0) return;
        try
        {
            var key = _vm.SelectedServiceKey;
            if (string.IsNullOrEmpty(key))
            {
                ReplaceLog(Array.Empty<LogLineVm>());
                return;
            }
            var path = Path.Combine(_host.ServicesRoot, "logs", key + ".log");
            if (!File.Exists(path))
            {
                if (_lastLogKey != key)
                {
                    ReplaceLog(new[] { new LogLineVm { Text = "尚无日志文件 logs/" + key + ".log" } });
                    _lastLogKey = key!;
                    _lastLogLength = -1;
                }
                return;
            }

            var info = new FileInfo(path);
            if (_lastLogKey == key && info.Length == _lastLogLength) return;
            if (_lastLogKey != key)
            {
                _renderedLog.Clear();
                LogBox.Document.Blocks.Clear();
            }
            _lastLogKey = key!;
            _lastLogLength = info.Length;

            string text;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(fs))
                text = reader.ReadToEnd();

            var lines = text.Replace("\r\n", "\n").Split('\n');
            string[] take;
            if (lines.Length > 400)
            {
                take = new string[400];
                Array.Copy(lines, lines.Length - 400, take, 0, 400);
            }
            else take = lines;
            var next = new LogLineVm[take.Length];
            for (var i = 0; i < take.Length; i++)
                next[i] = new LogLineVm { Text = take[i], IsError = IsErrorLine(take[i]) };
            _programmaticLogScroll = true;
            SyncLogDocument(next);
            if (_vm.FollowLog) LogBox.ScrollToEnd();
            Dispatcher.BeginInvoke(() => _programmaticLogScroll = false, DispatcherPriority.Background);
        }
        catch (Exception ex)
        {
            ReplaceLog(new[] { new LogLineVm { Text = "日志读取失败：" + SafeMessage(ex), IsError = true } });
        }
        finally
        {
            Interlocked.Exchange(ref _logGate, 0);
        }
    }

    void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_allowClose) return;
        e.Cancel = true;
        _hideToTray();
    }

    async void Refresh_Click(object sender, RoutedEventArgs e) => await _refreshAll(true);
    void Repos_Click(object sender, RoutedEventArgs e) => _openRepos();
    void Secrets_Click(object sender, RoutedEventArgs e) => _openSecrets();
    void Cache_Click(object sender, RoutedEventArgs e) => OpenCacheCleanup();
    void Theme_Click(object sender, RoutedEventArgs e) => ThemeManager.Toggle();
    void BoardTab_Click(object sender, RoutedEventArgs e) => ShowBoardTab();
    void ServicesTab_Click(object sender, RoutedEventArgs e) => ShowServicesTab();

    void ColumnRail_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string key })
            _vm.SelectColumn(key);
    }

    void TypeFilter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string key })
            _vm.SelectTypeFilter(key);
    }

    void TypeGroup_Click(object sender, RoutedEventArgs e) => _vm.ToggleGroupByType();

    void ResetTypeFilter_Click(object sender, RoutedEventArgs e) => _vm.ResetTypeFilter();

    void OpenIssue_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string url })
            OpenUrl(url);
        e.Handled = true;
    }

    void OpenUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            WithWebViewHidden(() =>
                MessageBox.Show(this, "无法打开浏览器：" + SafeMessage(ex), "Workflow Board",
                    MessageBoxButton.OK, MessageBoxImage.Warning));
        }
    }

    void Filter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag })
        {
            _vm.ServiceFilter = tag;
            _vm.ApplyServiceFilter();
            SyncChrome();
        }
    }

    void StartAll_Click(object sender, RoutedEventArgs e)
    {
        _host.Services.StartAll();
        RefreshServices();
    }

    void StopAll_Click(object sender, RoutedEventArgs e)
    {
        _host.Services.StopAll();
        RefreshServices();
    }

    void RefreshServices_Click(object sender, RoutedEventArgs e) => RefreshServices();

    void Maintain_Click(object sender, RoutedEventArgs e)
    {
        WithWebViewHidden(() =>
        {
            var win = new ServiceEditorWindow(_host) { Owner = this };
            win.ShowDialog();
            _host.ReloadServicesLocation();
            RefreshServices();
        });
    }

    void StartRow_Click(object sender, RoutedEventArgs e)
    {
        if (!TrySelectRow(sender, out var key)) return;
        _host.Services.StartWithDeps(key);
        RefreshServices();
        e.Handled = true;
    }

    void StopRow_Click(object sender, RoutedEventArgs e)
    {
        if (!TrySelectRow(sender, out var key)) return;
        _host.Services.StopWithDependents(key);
        RefreshServices();
        e.Handled = true;
    }

    void RestartRow_Click(object sender, RoutedEventArgs e)
    {
        if (!TrySelectRow(sender, out var key)) return;
        _host.Services.RestartWithDeps(key);
        RefreshServices();
        e.Handled = true;
    }

    void OpenRow_Click(object sender, RoutedEventArgs e)
    {
        if (!TrySelectRow(sender, out var key)) return;
        var card = _vm.Services.FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase));
        if (card is null || !card.CanOpen || string.IsNullOrWhiteSpace(card.PageUrl)) return;
        _ = OpenServicePageAsync(card);
        e.Handled = true;
    }

    async Task OpenServicePageAsync(ServiceCardVm card)
    {
        if (Interlocked.CompareExchange(ref _pageOpenGate, 1, 0) != 0) return;
        try
        {
            var initial = card.PageUrl;
            if (string.IsNullOrWhiteSpace(initial)) return;
            _vm.ShowBoard = false;
            _vm.ShowServicePage = true;
            ServicePageHost.BindService(card.Key, card.Name, card.Port, initial!);
            _previewKind = card.KindKey;
            SyncChrome();
            await PresentServicePageAsync(card, initial!).ConfigureAwait(true);
        }
        finally
        {
            Interlocked.Exchange(ref _pageOpenGate, 0);
        }
    }

    async Task ResumeServicePageAsync()
    {
        var card = CurrentPageCard();
        if (card is null || string.IsNullOrWhiteSpace(card.PageUrl)) return;
        ServicePageHost.BindService(card.Key, card.Name, card.Port, card.PageUrl!);
        await PresentServicePageAsync(card, card.PageUrl!).ConfigureAwait(true);
    }

    async Task PresentServicePageAsync(ServiceCardVm card, string initial)
    {
        if (!_vm.ShowServices || !_vm.ShowServicePage || !IsVisible)
        {
            ServicePageHost.HideBrowserSurface();
            return;
        }

        if (card.KindKey is "stopped" or "error")
        {
            _waitingToOpenPage = false;
            ServicePageHost.HideBrowserSurface();
            ServicePageHost.ShowNotRunning(card.Name, card.Port, starting: false);
            return;
        }

        if (card.KindKey == "starting" || _waitingToOpenPage)
        {
            _waitingToOpenPage = true;
            ServicePageHost.HideBrowserSurface();
            ServicePageHost.ShowNotRunning(card.Name, card.Port, starting: true);
            if (card.KindKey != "running") return;
        }

        ServicePageHost.ShowBrowser();
        var page = await _webViews.ShowAsync(card.Key, initial, navigateIfNew: true).ConfigureAwait(true);
        if (page is null)
        {
            ServicePageHost.ShowRuntimeMissing(_webViews.EnvironmentError ?? "");
            return;
        }

        _waitingToOpenPage = false;
        ServicePageHost.SyncChromeFromManager();
        _webViews.FocusActiveView();
        if (_reloadPreviewWhenRunning)
            ReloadPreviewKeepingUrl();
    }

    void ReloadPreviewKeepingUrl()
    {
        _reloadPreviewWhenRunning = false;
        var url = ServicePageHost.CurrentUrl;
        if (_webViews.ActivePage?.View.CoreWebView2 is null)
        {
            if (!string.IsNullOrWhiteSpace(url))
                _webViews.NavigateActive(url);
            return;
        }

        var source = _webViews.CurrentUrl;
        if (string.IsNullOrWhiteSpace(source)
            || string.Equals(source, "about:blank", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(url))
                _webViews.NavigateActive(url);
            return;
        }

        ServicePageHost.Reload();
    }

    void SyncOpenServicePage()
    {
        if (!_vm.ShowServicePage) return;
        var card = CurrentPageCard();
        if (card is null)
        {
            ReturnToServiceList(keepAlive: true);
            return;
        }
        ServicePageHost.BindService(card.Key, card.Name, card.Port, card.PageUrl ?? ServicePageHost.InitialUrl);
        var previousKind = _previewKind;
        _previewKind = card.KindKey;
        var reload = ServicePreviewControlState.ShouldReloadWhenRunning(
            _previewOperation, previousKind, card.KindKey);
        if (reload) _reloadPreviewWhenRunning = true;

        if ((_waitingToOpenPage || reload) && card.KindKey == "running")
        {
            _previewOperation = ServicePreviewControlState.Settle(_previewOperation, card.KindKey);
            var resumeUrl = string.IsNullOrWhiteSpace(ServicePageHost.CurrentUrl)
                ? (card.PageUrl ?? ServicePageHost.InitialUrl)
                : ServicePageHost.CurrentUrl;
            _ = PresentServicePageAsync(card, resumeUrl);
            SyncPageChrome();
            return;
        }

        if (card.KindKey == "starting"
            || _previewOperation is ServicePreviewOperation.Starting or ServicePreviewOperation.Restarting)
        {
            _waitingToOpenPage = true;
            ServicePageHost.HideBrowserSurface();
            ServicePageHost.ShowNotRunning(card.Name, card.Port, starting: true);
            _previewOperation = ServicePreviewControlState.Settle(_previewOperation, card.KindKey);
            SyncPageChrome();
            return;
        }

        if (card.KindKey is "stopped" or "error")
        {
            _waitingToOpenPage = false;
            _reloadPreviewWhenRunning = false;
            _previewOperation = ServicePreviewControlState.Settle(_previewOperation, card.KindKey);
            if (_previewOperation == ServicePreviewOperation.Restarting && previousKind == "running")
            {
                ServicePageHost.HideBrowserSurface();
                ServicePageHost.ShowNotRunning(card.Name, card.Port, starting: true);
                SyncPageChrome();
                return;
            }
            if (_previewOperation == ServicePreviewOperation.Restarting)
                _previewOperation = ServicePreviewOperation.None;
            ServicePageHost.HideBrowserSurface();
            ServicePageHost.ShowNotRunning(card.Name, card.Port, starting: false);
        }
        else
        {
            _previewOperation = ServicePreviewControlState.Settle(_previewOperation, card.KindKey);
        }
        SyncPageChrome();
    }

    ServiceCardVm? CurrentPageCard()
    {
        var key = ServicePageHost.ServiceId;
        if (string.IsNullOrWhiteSpace(key)) key = _vm.SelectedServiceKey ?? "";
        return _vm.Services.FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase));
    }

    void StartAndOpenCurrentPage()
    {
        var card = CurrentPageCard();
        if (card is null) return;
        BeginPreviewStart(card, restart: false);
    }

    void ReturnToServiceList(bool keepAlive)
    {
        var key = ServicePageHost.ServiceId;
        _waitingToOpenPage = false;
        _reloadPreviewWhenRunning = false;
        _previewOperation = ServicePreviewOperation.None;
        if (keepAlive) _webViews.HideActiveKeepAlive();
        else if (!string.IsNullOrWhiteSpace(key)) _webViews.DisposeService(key);
        ServicePageHost.HideBrowserSurface();
        _vm.ShowServicePage = false;
        SyncChrome();
        RefreshLog();
    }

    void SyncWebViewSurface()
    {
        if (!_vm.ShowServices || !_vm.ShowServicePage || !IsVisible)
            ServicePageHost.HideBrowserSurface();
    }

    void WithWebViewHidden(Action action)
    {
        ServicePageHost.HideBrowserSurface();
        try { action(); }
        finally
        {
            if (_vm.ShowServices && _vm.ShowServicePage && IsVisible)
                _ = ResumeServicePageAsync();
        }
    }

    void DisposeWebViews()
    {
        try { _webViews.Dispose(); } catch { /* shutdown must not throw */ }
    }

    bool TrySelectRow(object sender, out string key)
    {
        key = "";
        if (sender is not FrameworkElement { Tag: string tag } || string.IsNullOrWhiteSpace(tag))
            return false;
        key = tag;
        _vm.SelectedServiceKey = key;
        _lastLogKey = "";
        RefreshLog();
        return true;
    }

    void ServiceCard_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && FindAncestor<Button>(source) != null)
            return;
        if (sender is FrameworkElement { Tag: string key })
        {
            _vm.SelectedServiceKey = key;
            _lastLogKey = "";
            RefreshLog();
        }
    }

    static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current != null)
        {
            if (current is T match) return match;
            current = System.Windows.Media.VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    void IssueRow_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && FindAncestor<Button>(source) != null)
            return;
        if (sender is FrameworkElement { Tag: string id })
            _vm.SelectIssueById(id);
    }

    void IssueBody_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        if (e.Uri != null)
            OpenUrl(e.Uri.IsAbsoluteUri ? e.Uri.AbsoluteUri : e.Uri.ToString());
        e.Handled = true;
    }

    void IssueBodyBox_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled) return;
        var viewer = FindDescendant<ScrollViewer>(IssueBodyBox);
        if (viewer is null || viewer.ScrollableHeight <= 0) return;
        var lines = SystemParameters.WheelScrollLines;
        var step = lines < 0 ? viewer.ViewportHeight : Math.Max(1, lines) * 16;
        viewer.ScrollToVerticalOffset(viewer.VerticalOffset - Math.Sign(e.Delta) * step);
        e.Handled = true;
    }

    void RenderIssueBody()
    {
        if (IssueBodyBox is null) return;
        var body = _vm.SelectedIssue?.Body;
        var blocks = IssueMarkdownParser.Parse(body);
        IssueBodyBox.Document = IssueMarkdownRenderer.ToFlowDocument(blocks, OpenUrl);
        IssueBodyBox.ScrollToHome();
    }

    void FollowLog_Click(object sender, RoutedEventArgs e)
    {
        _vm.FollowLog = !_vm.FollowLog;
        SyncChrome();
        if (_vm.FollowLog) ScrollLogToEnd();
    }

    void ScrollLogToEnd()
    {
        _programmaticLogScroll = true;
        LogBox.ScrollToEnd();
        Dispatcher.BeginInvoke(() => _programmaticLogScroll = false, DispatcherPriority.Background);
    }

    void LogBox_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled) return;
        var viewer = FindDescendant<ScrollViewer>(LogBox);
        if (viewer is null || viewer.ScrollableHeight <= 0) return;
        var lines = SystemParameters.WheelScrollLines;
        var step = lines < 0 ? viewer.ViewportHeight : Math.Max(1, lines) * 16;
        viewer.ScrollToVerticalOffset(viewer.VerticalOffset - Math.Sign(e.Delta) * step);
        e.Handled = true;
    }

    void LogBox_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_programmaticLogScroll || e.VerticalChange == 0) return;
        var atBottom = e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - 8;
        var leftBottom = e.VerticalOffset + e.ViewportHeight < e.ExtentHeight - 16;
        if (leftBottom && _vm.FollowLog)
        {
            _vm.FollowLog = false;
            SyncChrome();
        }
        else if (atBottom && !_vm.FollowLog)
        {
            _vm.FollowLog = true;
            SyncChrome();
        }
    }

    static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            var nested = FindDescendant<T>(child);
            if (nested != null) return nested;
        }
        return null;
    }

    void ClearLog_Click(object sender, RoutedEventArgs e) => ReplaceLog(Array.Empty<LogLineVm>());

    void ReplaceLog(IReadOnlyList<LogLineVm> lines)
    {
        _programmaticLogScroll = true;
        _vm.LogLines.Clear();
        foreach (var line in lines) _vm.LogLines.Add(line);
        _vm.NotifyLogChanged();
        _renderedLog.Clear();
        LogBox.Document.Blocks.Clear();
        foreach (var line in lines)
        {
            _renderedLog.Add(line.Text);
            LogBox.Document.Blocks.Add(MakeLogParagraph(line));
        }
        Dispatcher.BeginInvoke(() => _programmaticLogScroll = false, DispatcherPriority.Background);
    }

    void SyncLogDocument(IReadOnlyList<LogLineVm> next)
    {
        var drop = PrefixDrop(_renderedLog, next);
        if (drop < 0)
        {
            ReplaceLog(next);
            return;
        }

        for (var i = 0; i < drop && LogBox.Document.Blocks.FirstBlock != null; i++)
        {
            LogBox.Document.Blocks.Remove(LogBox.Document.Blocks.FirstBlock);
            if (_renderedLog.Count > 0) _renderedLog.RemoveAt(0);
        }

        var keep = _renderedLog.Count;
        for (var i = keep; i < next.Count; i++)
        {
            _renderedLog.Add(next[i].Text);
            LogBox.Document.Blocks.Add(MakeLogParagraph(next[i]));
        }

        _vm.LogLines.Clear();
        foreach (var line in next) _vm.LogLines.Add(line);
        _vm.NotifyLogChanged();
    }

    static int PrefixDrop(IReadOnlyList<string> previous, IReadOnlyList<LogLineVm> next)
    {
        if (previous.Count == 0) return next.Count == 0 ? 0 : -1;
        for (var drop = 0; drop <= previous.Count; drop++)
        {
            var kept = previous.Count - drop;
            if (kept > next.Count) continue;
            var match = true;
            for (var i = 0; i < kept; i++)
            {
                if (!string.Equals(previous[drop + i], next[i].Text, StringComparison.Ordinal))
                {
                    match = false;
                    break;
                }
            }
            if (match) return drop;
        }
        return -1;
    }

    Paragraph MakeLogParagraph(LogLineVm line)
    {
        var paragraph = new Paragraph
        {
            Margin = new Thickness(14, 0, 0, 5),
            TextIndent = -14,
            LineHeight = 18,
            FontFamily = (FontFamily)FindResource("MonoFont"),
            FontSize = 11.5,
            Tag = line,
        };
        var text = line.Text ?? "";
        var stamp = LogTimestamp.Match(text);
        if (stamp.Success)
        {
            paragraph.Inlines.Add(new Run(stamp.Value) { Foreground = ThemeBrushes.TextFaint });
            var rest = text.Substring(stamp.Length);
            if (rest.Length > 0)
                paragraph.Inlines.Add(new Run(rest) { Foreground = line.Foreground });
        }
        else
        {
            paragraph.Inlines.Add(new Run(text) { Foreground = line.Foreground });
        }
        return paragraph;
    }

    void RecolorLogDocument()
    {
        foreach (var block in LogBox.Document.Blocks)
        {
            if (block is not Paragraph paragraph || paragraph.Tag is not LogLineVm line) continue;
            var first = true;
            foreach (var inline in paragraph.Inlines)
            {
                if (inline is not Run run) continue;
                run.Foreground = first && LogTimestamp.IsMatch(line.Text ?? "")
                    ? ThemeBrushes.TextFaint
                    : line.Foreground;
                first = false;
            }
        }
    }

    static bool IsErrorLine(string line)
    {
        if (string.IsNullOrEmpty(line)) return false;
        return line.Contains("error", StringComparison.OrdinalIgnoreCase)
            || line.Contains("fail", StringComparison.OrdinalIgnoreCase)
            || line.Contains("exception", StringComparison.OrdinalIgnoreCase)
            || line.Contains("错误", StringComparison.Ordinal)
            || line.Contains("失败", StringComparison.Ordinal);
    }

    static string SafeMessage(Exception ex)
    {
        var msg = ex.Message ?? "";
        if (ex is SecretStoreException) return msg;
        return msg.Replace('\n', ' ').Replace('\r', ' ');
    }
}
