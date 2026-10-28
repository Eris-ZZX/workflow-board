using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace WorkflowBoard;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm = new();
    private readonly BoardClient _client;
    private readonly CancellationTokenSource _cts = new();
    private readonly System.Windows.Threading.DispatcherTimer _timer;

    private const bool DefaultDockRight = true;
    private const double CollapsedWidth = 40;
    private const double CollapsedHeight = 140;
    private const double ExpandedWidth = 250;
    private const double ExpandedHeight = 240;

    private bool _dockedRight = DefaultDockRight;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;
        _client = new BoardClient(BoardClient.DefaultBaseUrl);
        ApplyLayout();

        _timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _timer.Tick += async (_, _) => await LoadBoardAsync();
        _timer.Start();

        Loaded += async (_, _) =>
        {
            await EnsureServerAsync();
            await LoadBoardAsync();
        };
        Closing += (_, _) => _cts.Cancel();
    }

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

    // —— 布局：收起 40×140 / 展开 250×240，贴边侧直角、内侧圆角 ——

    private void ApplyLayout()
    {
        var expanded = _vm.IsExpanded;
        var newHeight = expanded ? ExpandedHeight : CollapsedHeight;
        var newWidth = expanded ? ExpandedWidth : CollapsedWidth;

        // 展开/收起时以垂直中心为锚点，避免窗口整体往下长。
        var hadHeight = !double.IsNaN(Height) && Height > 0 && !double.IsNaN(Top);
        if (hadHeight && Math.Abs(newHeight - Height) > 0.5)
            Top -= (newHeight - Height) / 2;

        Width = newWidth;
        Height = newHeight;

        CollapsedList.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
        ExpandedRoot.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;

        // 贴右：圆角在左；贴左：圆角在右。
        Shell.CornerRadius = _dockedRight ? new CornerRadius(10, 0, 0, 10) : new CornerRadius(0, 10, 10, 0);
        DockRightButton.Opacity = _dockedRight ? 1 : 0.45;
        DockLeftButton.Opacity = _dockedRight ? 0.45 : 1;

        var wa = SystemParameters.WorkArea;
        Left = _dockedRight ? wa.Right - Width : wa.Left;
        Top = double.IsNaN(Top)
            ? wa.Top + (wa.Height - Height) / 2
            : Math.Max(wa.Top, Math.Min(Top, wa.Bottom - Height));
    }

    private void DockLeft_Click(object sender, RoutedEventArgs e)
    {
        _dockedRight = false;
        _vm.Collapse();
        ApplyLayout();
    }

    private void DockRight_Click(object sender, RoutedEventArgs e)
    {
        _dockedRight = true;
        _vm.Collapse();
        ApplyLayout();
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

    // 顶栏空白处按下也走「点空白 → 收回」。
    private void TopBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_vm.IsExpanded)
        {
            _vm.Collapse();
            ApplyLayout();
        }
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    // 点空白（展开态）→ 收回。
    private void Shell_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_vm.IsExpanded) return;
        _vm.Collapse();
        ApplyLayout();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _vm.IsExpanded)
        {
            _vm.Collapse();
            ApplyLayout();
            e.Handled = true;
        }
    }

    private void Card_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement { DataContext: CardVm card }) OpenUrl(card.Url);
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
            MessageBox.Show(this, "打开链接失败: " + ex.Message, "Workflow Board",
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
            // 跨屏 DPI 变化后重新贴合工作区边缘。
            ApplyLayout();
        }
        return IntPtr.Zero;
    }
}
