using System;
using System.Diagnostics;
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
    private const double CollapsedHeight = 140;
    private const double ExpandedWidth = 250;
    private const double ExpandedHeight = 240;

    /// <summary>距工作区左右边缘多少 DIP 内松手即吸附（可微调）。</summary>
    private const double SnapThreshold = 12;

    private TrayIcon? _tray;
    private bool _exitRequested;
    private bool _docked;
    private bool _dockedRight = true;

    private Point _dragOrigin;
    private bool _pressArmed;
    private bool _dragged;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;
        _client = new BoardClient(BoardClient.DefaultBaseUrl);

        // 首次启动贴在右侧边缘；之后位置完全由用户拖动决定。
        _docked = true;
        _dockedRight = true;
        ApplyLayout();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _timer.Tick += async (_, _) => await LoadBoardAsync();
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
            exit: ExitApp,
            toggleAutoStart: OnToggleAutoStart);
        _tray.BindVisibilityLabel(() => IsVisible ? "隐藏看板" : "显示看板");
        _tray.SetDockState(_docked, _dockedRight);
    }

    // —— 托盘 / 生命周期 ——

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_exitRequested)
        {
            _cts.Cancel();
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
        _vm.Status = reason switch
        {
            "already-running" => "服务已运行",
            "started" => "已拉起服务",
            "no-repo-root" => "未找到仓库根（无法拉起服务）",
            _ => "服务不可用: " + reason,
        };
    }

    private async Task LoadBoardAsync()
    {
        try
        {
            var board = await _client.GetBoardAsync(_cts.Token);
            _vm.ApplyBoard(board);
            _vm.Status = board is null ? "无数据" : "已同步";
        }
        catch (OperationCanceledException)
        {
            // 窗口关闭中，忽略。
        }
        catch (Exception ex)
        {
            _vm.Status = "拉取失败: " + ex.Message;
        }
    }

    // —— 尺寸 / 贴边 ——

    /// <summary>
    /// 只调尺寸与视觉状态。贴边时跟随边缘，浮动时绝不改写 Left/Top。
    /// </summary>
    private void ApplyLayout()
    {
        var expanded = _vm.IsExpanded;
        var newHeight = expanded ? ExpandedHeight : CollapsedHeight;
        var newWidth = expanded ? ExpandedWidth : CollapsedWidth;

        // 展开/收起以垂直中心为锚点，避免窗口整体往下长。
        var hadSize = !double.IsNaN(Height) && Height > 0 && !double.IsNaN(Top);
        if (hadSize && Math.Abs(newHeight - Height) > 0.5)
            Top -= (newHeight - Height) / 2;

        Width = newWidth;
        Height = newHeight;

        CollapsedList.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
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
    /// 窗口级 Preview 接管拖拽：按钮/滚动条上的按下不参与；
    /// 移动超过系统阈值 → DragMove（可自由拖）；未移动就松手 → 视作点击。
    /// </summary>
    private void Window_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInteractive(e.OriginalSource as DependencyObject))
        {
            _pressArmed = false;
            return;
        }

        _dragOrigin = e.GetPosition(this);
        _pressArmed = true;
        _dragged = false;
    }

    private void Window_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_pressArmed) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _pressArmed = false;
            return;
        }

        var delta = e.GetPosition(this) - _dragOrigin;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        _pressArmed = false;
        _dragged = true;

        // 拖动结束后再决定贴不贴边；DragMove 自身会阻塞到松开左键。
        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // 鼠标在拖动真正开始前已抬起。
            return;
        }
        // DragMove 已经吃掉了本次松手，所以在这里复位拖拽标记。
        _dragged = false;
        _pressArmed = false;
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

        // 未拖动即点击空白 → 收回（展开态）。
        if (_vm.IsExpanded)
        {
            _vm.Collapse();
            ApplyLayout();
        }
    }

    /// <summary>窗口失焦或鼠标离开时清掉待定按压，避免状态残留到下一次点击。</summary>
    private void Window_Deactivated(object? sender, EventArgs e)
    {
        _pressArmed = false;
        _dragged = false;
    }

    /// <summary>按钮、滚动条、滚动箭头、卡片等自身有交互语义的元素不参与窗口拖拽。</summary>
    private static bool IsInteractive(DependencyObject? source)
    {
        for (var node = source; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is ButtonBase or Thumb or ScrollBar) return true;
            if (node is FrameworkElement { Name: "CardRoot" }) return true;
        }
        return false;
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
        if (sender is Button { Tag: string key })
        {
            _vm.ToggleExpand(key);
            ApplyLayout();
        }
    }

    private void Collapse_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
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
