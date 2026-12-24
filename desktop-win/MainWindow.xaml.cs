using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
namespace WorkflowBoard;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm = new();
    private readonly BoardClient _client;
    private readonly CancellationTokenSource _cts = new();
    private readonly DispatcherTimer _timer;

    private const double CollapsedWidth = 40;
    private const double CollapsedRailHeight = 140;
    private const double RingSlotHeight = 42;
    private const int RingSlotsVisible = 3;
    private const double ExpandedWidth = 250;
    // 展开顶栏：同步行 + 花费文案 + 圆环行。圆环行约 44，卡片区保持原来的高度。
    private const double ExpandedHeight = 300;

    /// <summary>距工作区左右边缘多少 DIP 内松手即吸附（可微调）。</summary>
    private const double SnapThreshold = 12;

    private TrayIcon? _tray;
    private SecretsWindow? _secrets;
    private bool _exitRequested;
    private bool _reviving;
    private bool _loading;
    private bool _docked;
    private bool _dockedRight = true;

    private Point _dragOrigin;
    private bool _pressArmed;
    private bool _dragged;
    private bool _suppressClick;
    private bool _collapseOnRelease;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;
        _client = new BoardClient(BoardClient.DefaultBaseUrl);
        // 首次启动贴在右侧边缘；之后位置完全由用户拖动决定。
        _docked = true;
        _dockedRight = true;
        _vm.PropertyChanged += (_, e) =>
        {
            // 展开高度固定。收起态只在圆环个数跨过 1/2/3 档时改高度，避免 5 秒轮询把窗口重新吸附。
            if (e.PropertyName != nameof(MainViewModel.Rings) || _vm.IsExpanded) return;
            if (!double.IsNaN(Height) && Math.Abs(Height - CollapsedHeightForRings()) < 0.5) return;
            ApplyLayout();
        };
        ApplyLayout();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _timer.Tick += async (_, _) =>
        {
            // 冷启动时一次拉取（DPAPI 解密 + Dashboard）可能超过 5 秒；
            // 不加这道闸，每 5 秒就叠一层请求，越叠越慢。
            if (_loading) return;
            await LoadBoardAsync();
        };
        _timer.Start();

        Loaded += async (_, _) =>
        {
            await EnsureServerAsync();
            await LoadBoardAsync();
        };
        Closing += OnClosing;
        Deactivated += Window_Deactivated;
        SourceInitialized += (_, _) => CreateTray();
    }

    private void CreateTray()
    {
        if (_tray is not null) return;
        _tray = new TrayIcon(
            toggleVisible: ToggleVisible,
            dockLeft: () => DockToEdge(right: false),
            dockRight: () => DockToEdge(right: true),
            refresh: () => _ = LoadBoardAsync(),
            configureRepos: () => _ = ConfigureReposAsync(),
            configureSecrets: () => _ = ConfigureSecretsAsync(),
            exit: ExitApp,
            toggleAutoStart: OnToggleAutoStart);
        _tray.BindVisibilityLabel(() => IsVisible ? "隐藏看板" : "显示看板");
        _tray.SetDockState(_docked, _dockedRight);
    }

    private RepoPickerWindow? _picker;

    /// <summary>
    /// 托盘「配置跟踪仓」：打开弹窗勾选 → PUT /api/repos（服务端写 repos.yaml 并热重载）
    /// → 成功后立刻用新仓清单重拉看板。同一时刻只允许一个弹窗。
    /// </summary>
    private async Task ConfigureReposAsync()
    {
        if (_picker is not null)
        {
            _picker.Activate();
            return;
        }

        // 弹窗自己拉数据；这里先确保服务在跑（冷启动时壳会去拉）。
        if (!await _client.IsHealthyAsync(TimeSpan.FromSeconds(2), _cts.Token).ConfigureAwait(true))
        {
            await EnsureServerAsync().ConfigureAwait(true);
        }

        var picker = new RepoPickerWindow(_client, LoadBoardAsync);
        picker.Owner = this;
        picker.Closed += (_, _) =>
        {
            var saved = picker.Saved;
            var summary = picker.SaveSummary;
            _picker = null;
            if (!saved) return;
            _vm.SetStatusOnly(summary);
            _tray?.ShowBalloon("跟踪仓已更新", summary);
        };
        _picker = picker;
        picker.Show();
        picker.Activate();
    }

    /// <summary>托盘「密钥配置」：写入本机 DPAPI 文件，并让服务丢掉花费/网关缓存。</summary>
    private async Task ConfigureSecretsAsync()
    {
        if (_secrets is not null)
        {
            _secrets.Activate();
            return;
        }

        if (!await _client.IsHealthyAsync(TimeSpan.FromSeconds(2), _cts.Token).ConfigureAwait(true))
            await EnsureServerAsync().ConfigureAwait(true);

        var window = new SecretsWindow(_client, ServerProbe.RepoRoot) { Owner = this };
        window.Closed += (_, _) =>
        {
            var saved = window.Saved;
            var summary = window.SaveSummary;
            _secrets = null;
            if (!saved) return;
            _vm.SetStatusOnly(summary);
            _tray?.ShowBalloon("密钥已更新", summary);
            _ = LoadBoardAsync();
        };
        _secrets = window;
        window.Show();
        window.Activate();
    }

    // —— 托盘 / 生命周期 ——

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_exitRequested)
        {
            _cts.Cancel();
            _picker?.Close();
            _picker = null;
            _secrets?.Close();
            _secrets = null;
            _tray?.Dispose();
            _tray = null;
            return;
        }

        // 关窗 = 收回托盘，不退出进程；轮询与 server 探测照常。
        e.Cancel = true;
        Hide();
        _tray?.ShowBalloon("Workflow Board", "已最小化到托盘；右键托盘图标可退出。");
    }

    private void ToggleVisible()
    {
        if (IsVisible && WindowState != WindowState.Minimized)
        {
            Hide();
            return;
        }
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void ExitApp()
    {
        _exitRequested = true;
        _timer.Stop();
        Close();
        System.Windows.Application.Current?.Shutdown();
    }

    private void OnToggleAutoStart()
    {
        var ok = AutoStart.Toggle();
        _vm.Status = ok
            ? (AutoStart.IsEnabled() ? "已开启开机自启" : "已关闭开机自启")
            : "开机自启设置失败";
    }

    // —— 服务探测 / 轮询（行为不变） ——

    private async Task EnsureServerAsync()
    {
        var reason = await ServerProbe.EnsureServerAsync(_client.Http, _cts.Token);
        // 只写「服务」这一侧的提示；拉取结果由 LoadBoardAsync 决定，不能被这里覆盖。
        _vm.SetStatusOnly(reason switch
        {
            "already-running" => "服务已运行",
            "started" => "已拉起服务",
            "no-repo-root" => "未找到仓库根（无法拉起服务）",
            _ => "服务不可用: " + reason,
        });
    }

    private async Task LoadBoardAsync()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            // 花费与看板并行：花费失败不得改写看板同步态，也不得拖垮列数据。
            var boardTask = LoadBoardCoreAsync();
            var spendTask = LoadSpendCoreAsync();
            var gatewayTask = LoadGatewayCoreAsync();
            var results = await Task.WhenAll(boardTask, spendTask, gatewayTask);

            // 三路全失败 ≈ 本机服务已经没了（node 崩溃 / 机器休眠后进程退出）。
            // 之前只在启动时 EnsureServer 一次，服务一死就一直对着空端口轮询，
            // 两个圆环就永久停在 “—”。这里自愈：重新探测并拉起服务。
            if (results.Any(ok => ok)) return;
            if (_reviving || _cts.IsCancellationRequested) return;

            _reviving = true;
            try
            {
                await EnsureServerAsync();
                if (await ServerProbe.IsHealthyAsync(_client.Http, TimeSpan.FromSeconds(2), _cts.Token)
                    .ConfigureAwait(true))
                {
                    // 服务刚回来，立刻补一次全量，不用再等 5 秒（此时 _loading 仍是 true，
                    // 所以直接调 Core 版本，避免被重入闸挡掉）。
                    await Task.WhenAll(
                        LoadBoardCoreAsync(),
                        LoadSpendCoreAsync(),
                        LoadGatewayCoreAsync());
                }
            }
            catch (OperationCanceledException)
            {
                // 关闭中。
            }
            catch (Exception)
            {
                // 拉起失败：保持当前失败展示，下一轮继续尝试。
            }
            finally
            {
                _reviving = false;
            }
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>返回本次是否成功（供 <see cref="LoadBoardAsync"/> 判断服务是否还活着）。</summary>
    private async Task<bool> LoadBoardCoreAsync()
    {
        try
        {
            var board = await _client.GetBoardAsync(_cts.Token);
            _vm.ApplyBoard(board);
            return true;
        }
        catch (OperationCanceledException)
        {
            // 窗口关闭中，忽略。
            return true;
        }
        catch (BoardFetchException ex)
        {
            // 反序列化 / HTTP / 连接失败：顶栏必须变成失败态，不再假装「已同步」。
            _vm.ApplyFailure(ex.InnerException is null
                ? ex.Message
                : ex.Message + "（" + ex.InnerException.Message + "）");
            return false;
        }
        catch (Exception ex)
        {
            _vm.ApplyFailure(ex.Message);
            return false;
        }
    }

    private async Task<bool> LoadSpendCoreAsync()
    {
        try
        {
            var spend = await _client.GetSpendAsync(_cts.Token);
            _vm.ApplySpend(spend);
            return spend is { Ok: true };
        }
        catch (OperationCanceledException)
        {
            // 窗口关闭中，忽略。
            return true;
        }
        catch (Exception)
        {
            // 花费这一路单独降级，不调用 ApplyFailure，避免把看板标成拉取失败或反过来冒充已同步。
            _vm.ApplySpendFailure("花费拉取失败");
            return false;
        }
    }

    private async Task<bool> LoadGatewayCoreAsync()
    {
        try
        {
            var balances = await _client.GetGatewayBalancesAsync(_cts.Token);
            _vm.ApplyGateway(balances);
            return balances is { Ok: true };
        }
        catch (OperationCanceledException)
        {
            // 窗口关闭中，忽略。
            return true;
        }
        catch (Exception)
        {
            _vm.ApplyGateway(new GatewayBalances { Ok = false, Error = "网关余额拉取失败" });
            return false;
        }
    }

    // —— 尺寸 / 贴边 ——

    private double CollapsedHeightForRings()
    {
        var count = Math.Max(1, _vm.Rings.Count);
        var slots = Math.Min(count, RingSlotsVisible);
        return CollapsedRailHeight + slots * RingSlotHeight;
    }

    /// <summary>
    /// 只调尺寸与视觉状态。贴边时跟随边缘，浮动时绝不改写 Left/Top。
    /// </summary>

    private void ApplyLayout()
    {
        var expanded = _vm.IsExpanded;
        var newHeight = expanded ? ExpandedHeight : CollapsedHeightForRings();
        var newWidth = expanded ? ExpandedWidth : CollapsedWidth;

        // 展开/收起以垂直中心为锚点，避免窗口整体往下长。
        var hadSize = !double.IsNaN(Height) && Height > 0 && !double.IsNaN(Top);
        if (hadSize && Math.Abs(newHeight - Height) > 0.5)
            Top -= (newHeight - Height) / 2;

        Width = newWidth;
        Height = newHeight;

        CollapsedRoot.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
        ExpandedRoot.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;

        ApplyChromeState();

        if (_docked) SnapToDockedEdge();
        else ClampIntoWorkArea();
    }

    /// <summary>圆角镜像：贴边侧直角；浮动时四角都圆。托盘/顶栏状态同步。</summary>
    private void ApplyChromeState()
    {
        Shell.CornerRadius = !_docked
            ? new CornerRadius(10)
            : _dockedRight ? new CornerRadius(10, 0, 0, 10) : new CornerRadius(0, 10, 10, 0);

        DockRightButton.Opacity = _docked && _dockedRight ? 1 : 0.45;
        DockLeftButton.Opacity = _docked && !_dockedRight ? 1 : 0.45;
        _tray?.SetDockState(_docked, _dockedRight);
    }

    /// <summary>显式贴边（顶栏图标 / 右键菜单 / 托盘菜单 / 启动初值）。</summary>
    private void DockToEdge(bool right)
    {
        _docked = true;
        _dockedRight = right;
        ApplyLayout();
    }

    private void Undock()
    {
        if (!_docked) return;
        _docked = false;
        ApplyChromeState();
    }

    private void SnapToDockedEdge()
    {
        var wa = WorkArea();
        Left = _dockedRight ? wa.Right - Width : wa.Left;
        Top = double.IsNaN(Top)
            ? wa.Top + (wa.Height - Height) / 2
            : Math.Max(wa.Top, Math.Min(Top, wa.Bottom - Height));
    }

    private void ClampIntoWorkArea()
    {
        if (double.IsNaN(Left) || double.IsNaN(Top)) return;
        var wa = WorkArea();
        if (wa.Width <= 0 || wa.Height <= 0) return;
        Left = Math.Max(wa.Left, Math.Min(Left, wa.Right - Width));
        Top = Math.Max(wa.Top, Math.Min(Top, wa.Bottom - Height));
    }

    /// <summary>
    /// 当前显示器的工作区，换算成与本窗口 Left/Top 同一套 DIP 坐标。
    /// 做法：用 GetWindowRect 的物理尺寸 / WPF 逻辑尺寸得到本窗口此刻的真实缩放，
    /// 再把工作区相对窗口原点的物理偏移折成 DIP——不依赖全局 DPI 假定，
    /// 换副屏或 DPI 变化都不会算错。
    /// </summary>
    private Rect WorkArea()
    {
        var fallback = SystemParameters.WorkArea;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return fallback;
        if (!NativeMethods.GetWindowRect(hwnd, out var wr)) return fallback;
        if (wr.Width <= 0 || Width <= 0) return fallback;

        var monitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero) return fallback;

        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!NativeMethods.GetMonitorInfo(monitor, ref info)) return fallback;

        var scale = wr.Width / Width;
        if (scale <= 0) return fallback;

        return new Rect(
            Left + (info.rcWork.Left - wr.Left) / scale,
            Top + (info.rcWork.Top - wr.Top) / scale,
            (info.rcWork.Right - info.rcWork.Left) / scale,
            (info.rcWork.Bottom - info.rcWork.Top) / scale);
    }

    /// <summary>松手后：贴近左右边缘才吸附，否则解除钉边继续浮动。</summary>
    private void ResolveSnapAfterDrag()
    {
        var wa = WorkArea();
        if (wa.Width <= 0) return;

        var distLeft = Math.Abs(Left - wa.Left);
        var distRight = Math.Abs(wa.Right - (Left + Width));

        if (distLeft <= SnapThreshold && distLeft <= distRight)
            DockToEdge(right: false);
        else if (distRight <= SnapThreshold)
            DockToEdge(right: true);
        else
            Undock();
    }

    // —— 自由拖拽（收起条与展开详情都可用） ——

    /// <summary>
    /// 窗口级 Preview 接管拖拽：卡片/滚动条等自身有语义的元素不参与；
    /// 五行轨道行可以参与拖拽（收起条几乎全被它们铺满），
    /// 但拖动后的误触点击由 RailRow_Click 里的 ConsumeSuppressedClick 吃掉。
    /// </summary>
    private void Window_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // 上一次拖动遗留的抑制标记只作用于紧随其后的那一次点击。
        _suppressClick = false;

        if (IsInteractive(e.OriginalSource as DependencyObject))
        {
            _pressArmed = false;
            _collapseOnRelease = false;
            return;
        }

        _dragOrigin = e.GetPosition(this);
        _pressArmed = true;
        _dragged = false;

        // 只有「空白处」的单击才算收回；点在轨道行/按钮上由它们自己处理。
        _collapseOnRelease = _vm.IsExpanded && !IsOnControl(e.OriginalSource as DependencyObject);
    }

    private void Window_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_pressArmed) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _pressArmed = false;
            _collapseOnRelease = false;
            return;
        }

        var delta = e.GetPosition(this) - _dragOrigin;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        _pressArmed = false;
        _collapseOnRelease = false;
        _dragged = true;

        // DragMove 会阻塞到松开左键，之后才决定贴不贴边。
        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // 鼠标在拖动真正开始前已抬起。
            return;
        }

        _dragged = false;
        _suppressClick = true;
        ResolveSnapAfterDrag();
    }

    private void Window_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_pressArmed) return;
        _pressArmed = false;

        if (_dragged)
        {
            _dragged = false;
            return;
        }

        if (!_collapseOnRelease) return;
        _collapseOnRelease = false;

        // 空白处单击 → 收回（展开态）。
        _vm.Collapse();
        ApplyLayout();
    }

    /// <summary>该次按下是否落在可点击控件上（按钮/滚动条/卡片等）。</summary>
    private static bool IsOnControl(DependencyObject? source)
    {
        for (var node = source; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is ButtonBase or Thumb or ScrollBar) return true;
            if (node is FrameworkElement { Name: "CardRoot" }) return true;
        }
        return false;
    }

    /// <summary>窗口失焦或鼠标离开时清掉待定按压，避免状态残留到下一次点击。</summary>
    private void Window_Deactivated(object? sender, EventArgs e)
    {
        _pressArmed = false;
        _dragged = false;
        _collapseOnRelease = false;
    }

    /// <summary>
    /// 判断该元素是否「只能点击、不参与拖窗」。
    /// 五行轨道的大块行（RailRow）刻意放行——收起条几乎全被它们铺满，
    /// 否则整条就只剩 2px 的缝隙能拖。拖动后的误触点击另行抑制。
    /// </summary>
    private static bool IsInteractive(DependencyObject? source)
    {
        for (var node = source; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is FrameworkElement { Name: "CardRoot" }) return true;
            if (node is FrameworkElement { Name: "RailRow" }) continue;

            if (node is ButtonBase or Thumb or ScrollBar) return true;
        }
        return false;
    }

    /// <summary>拖完窗口后，吃掉紧随其后的那一次 Click（否则会顺手展开/收起）。</summary>
    private bool ConsumeSuppressedClick()
    {
        if (!_suppressClick) return false;
        _suppressClick = false;
        return true;
    }

    // —— 交互事件 ——

    private void DockLeft_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        DockToEdge(right: false);
    }

    private void DockRight_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        DockToEdge(right: true);
    }

    private void RailRow_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (ConsumeSuppressedClick()) return;
        if (sender is Button { Tag: string key })
        {
            _vm.ToggleExpand(key);
            ApplyLayout();
        }
    }

    private void Collapse_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (ConsumeSuppressedClick()) return;
        _vm.Collapse();
        ApplyLayout();
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => _ = LoadBoardAsync();

    private void HideToTray_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        Hide();
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => ExitApp();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _vm.IsExpanded)
        {
            _vm.Collapse();
            ApplyLayout();
            e.Handled = true;
        }
    }

    private void OpenGitHub_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { Tag: string url }) OpenUrl(url);
    }

    private void OpenUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, "打开链接失败: " + ex.Message, "Workflow Board",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var src = (HwndSource?)PresentationSource.FromVisual(this);
        if (src is null) return;
        src.AddHook(WndProc);
        NativeMethods.ApplyDarkChrome(src.Handle);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_DPICHANGED)
        {
            // DPI 变化：贴边时重新贴边缘，浮动时只钳制在工作区内。
            ApplyLayout();
        }
        return IntPtr.Zero;
    }
}
