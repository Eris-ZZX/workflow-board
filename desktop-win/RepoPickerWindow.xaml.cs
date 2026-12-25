using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using WorkflowBoard.Core.Board;

namespace WorkflowBoard;

/// <summary>
/// 托盘「配置跟踪仓」弹窗：搜索 + 多选可见 GitHub 仓 → 写回 repos.yaml → 让主窗口刷新看板。
/// 保存成功后自动关闭；失败留在弹窗里显示可读原因（网络 / 401 / 校验），可改完再存。
/// </summary>
public partial class RepoPickerWindow : Window
{
    private readonly RepoPickerViewModel _vm;
    private readonly CancellationTokenSource _cts = new();
    private bool _saved;
    private string _summary = "";

    public RepoPickerWindow(BoardService board, Func<Task> reloadBoard)
    {
        InitializeComponent();
        _vm = new RepoPickerViewModel(board, reloadBoard);
        DataContext = _vm;

        Loaded += async (_, _) =>
        {
            SearchBox.Focus();
            try
            {
                await _vm.LoadAsync(_cts.Token);
            }
            catch (OperationCanceledException)
            {
                // 弹窗在加载完成前被关掉。
            }
        };
        Closing += OnClosing;
        SourceInitialized += (_, _) => ThemeManager.ApplyChrome(new WindowInteropHelper(this).Handle);
        AppIcon.Apply(this);
        ThemeManager.Changed += OnThemeChanged;
        Closed += (_, _) => ThemeManager.Changed -= OnThemeChanged;
    }

    /// <summary>是否成功保存过（主窗口据此决定要不要提示）。</summary>
    public bool Saved => _saved;

    /// <summary>保存结果的简述（成功提示用）。</summary>
    public string SaveSummary => _summary;

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var ok = await _vm.SaveAsync(_cts.Token);
            if (!ok) return;
            _saved = true;
            _summary = _vm.Status;
            Close();
        }
        catch (OperationCanceledException)
        {
            // 关闭中。
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "保存失败: " + ex.Message, "配置跟踪仓",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void LoadMore_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await _vm.LoadMoreAsync(_cts.Token);
        }
        catch (OperationCanceledException)
        {
            // 关闭中。
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // 无边框窗口：从标题栏区域拖动。
        if (e.ButtonState != MouseButtonState.Pressed) return;
        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // 鼠标在拖动真正开始前已抬起。
        }
    }

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            // 立即执行搜索（不等绑定的 350ms 延迟）。
            _vm.Query = SearchBox.Text;
        }
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || ListScroll is null) return;
        if (ListScroll.IsMouseOver) return;
        ListScroll.ScrollToVerticalOffset(ListScroll.VerticalOffset - e.Delta);
        e.Handled = true;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_cts.IsCancellationRequested) _cts.Cancel();
    }

    void OnThemeChanged() => ThemeManager.ApplyChrome(new WindowInteropHelper(this).Handle);
}
