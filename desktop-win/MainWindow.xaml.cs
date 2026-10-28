using System;
using System.Diagnostics;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace WorkflowBoard;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm = new();
    private readonly BoardClient _client;
    private readonly CancellationTokenSource _cts = new();
    private readonly System.Windows.Threading.DispatcherTimer _timer;
    private const bool DefaultDockRight = true;
    private const double DockedWidth = 60;
    private const double DockedHeight = 300;
    private bool _dockedRight = DefaultDockRight;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;
        _client = new BoardClient(BoardClient.DefaultBaseUrl);
        ApplyDockState();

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
        ApplyDockState();
    }

    private async Task LoadBoardAsync()
    {
        try
        {
            var board = await _client.GetBoardAsync(_cts.Token);
            _vm.ApplyBoard(board);
            if (_vm.HasData) _vm.Status = "更新于 " + ShortTime(board?.FetchedAt);
        }
        catch (Exception ex)
        {
            _vm.Status = "拉取失败: " + ex.Message;
        }
    }

    private static string ShortTime(string? iso)
    {
        if (string.IsNullOrWhiteSpace(iso)) return "";
        return DateTime.TryParse(iso, out var d) ? d.ToLocalTime().ToString("HH:mm") : "";
    }

    // —— 贴边（精简骨架）：贴左/贴右、窄条宽度。完整贴边（吸附动画等）为后续优化 ——

    private void ApplyDockState()
    {
        DockList.Visibility = _vm.IsExpanded ? Visibility.Collapsed : Visibility.Visible;
        ExpandedPanel.Visibility = _vm.IsExpanded ? Visibility.Visible : Visibility.Collapsed;
        if (!_vm.IsExpanded)
        {
            Width = DockedWidth;
            Height = DockedHeight;
            ResetLeftRight(_dockedRight ? SystemParameters.WorkArea.Right - Width : SystemParameters.WorkArea.Left, WindowsVerticalCenter());
        }
    }

    private void ResetLeftRight(double x, double y)
    {
        Left = x;
        Top = y;
    }

    private double WindowsVerticalCenter()
        => SystemParameters.WorkArea.Top + (SystemParameters.WorkArea.Height - Height) / 2;

    private void DockLeft_Click(object sender, RoutedEventArgs e)
    {
        _dockedRight = false;
        _vm.Collapse();
        ApplyDockState();
    }

    private void DockRight_Click(object sender, RoutedEventArgs e)
    {
        _dockedRight = true;
        _vm.Collapse();
        ApplyDockState();
    }

    private void DockLine_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string key })
        {
            _vm.ToggleExpand(key);
            ApplyExpanded();
        }
    }

    private void Collapse_Click(object sender, RoutedEventArgs e)
    {
        _vm.Collapse();
        ApplyExpanded();
    }

    private void ApplyExpanded()
    {
        if (_vm.IsExpanded)
        {
            ExpandedPanel.Visibility = Visibility.Visible;
            DockList.Visibility = Visibility.Collapsed;
            Width = 260;
            Height = 420;
            if (Width > SystemParameters.WorkArea.Width - 40) Width = SystemParameters.WorkArea.Width - 40;
            if (Height > SystemParameters.WorkArea.Height - 40) Height = SystemParameters.WorkArea.Height - 40;
            if (_dockedRight) Left = SystemParameters.WorkArea.Right - Width;
            else Left = SystemParameters.WorkArea.Left;
            Top = WindowsVerticalCenter();
        }
        else
        {
            ApplyDockState();
        }
    }

    private void OpenGitHub_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string url } && !string.IsNullOrWhiteSpace(url))
        {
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
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var src = (HwndSource?)PresentationSource.FromVisual(this);
        if (src is null) return;
        src.AddHook(WndProc);
    }

    // Sizing clip: 拉伸到屏幕外时钳制窗口尺寸（与窄条策略一致的简单防护）
    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg is 0x0232 or 0x0234) // WM_SIZING / WM_SIZEMOVING
        {
            NativeMethods.GetWindowRect(hwnd, out var rect);
            var wa = SystemParameters.WorkArea;
            if (rect.Width > wa.Width - 40) { Width = wa.Width - 40; }
            if (rect.Height > wa.Height - 40) { Height = wa.Height - 40; }
        }
        return IntPtr.Zero;
    }
}