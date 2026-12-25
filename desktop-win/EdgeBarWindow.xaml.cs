using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace WorkflowBoard;

public partial class EdgeBarWindow : Window
{
    const double SnapThreshold = 12;

    readonly Action _openMain;
    readonly Action<string> _openColumn;
    readonly Func<bool, Task> _refresh;
    readonly Action _dockLeft;
    readonly Action _dockRight;
    readonly DispatcherTimer _timer;

    bool _allowClose;
    bool _docked = true;
    bool _dockedRight = true;
    Point _dragOrigin;
    bool _pressArmed;
    bool _dragged;
    int _pollGate;
    string? _pendingColumn;

    public EdgeBarWindow(
        ShellViewModel vm,
        Action openMain,
        Action<string> openColumn,
        Func<bool, Task> refresh,
        Action dockLeft,
        Action dockRight)
    {
        InitializeComponent();
        DataContext = vm;
        _openMain = openMain;
        _openColumn = openColumn;
        _refresh = refresh;
        _dockLeft = dockLeft;
        _dockRight = dockRight;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _timer.Tick += async (_, _) => await PollAsync();
        Loaded += (_, _) =>
        {
            DockToEdge(right: true);
            _timer.Start();
        };
        SizeChanged += (_, _) =>
        {
            if (_docked) SnapToDockedEdge();
        };
        Closing += (_, e) =>
        {
            if (_allowClose) return;
            e.Cancel = true;
            Hide();
        };
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            ThemeManager.ApplyChrome(hwnd);
        };
        ThemeManager.Changed += OnThemeChanged;
        Closed += (_, _) => ThemeManager.Changed -= OnThemeChanged;
    }

    void OnThemeChanged() => ThemeManager.ApplyChrome(new WindowInteropHelper(this).Handle);

    internal bool IsDocked => _docked;
    internal bool DockedRight => _dockedRight;

    internal void AllowClose() => _allowClose = true;

    internal void RefreshFromHost()
    {
        // Shared view-model is updated by MainWindow.RefreshAsync.
    }

    internal void SnapIfDocked()
    {
        if (_docked) SnapToDockedEdge();
    }

    internal void DockToEdge(bool right)
    {
        _docked = true;
        _dockedRight = right;
        Shell.CornerRadius = right ? new CornerRadius(14, 0, 0, 14) : new CornerRadius(0, 14, 14, 0);
        SnapToDockedEdge();
    }

    async Task PollAsync()
    {
        if (Interlocked.CompareExchange(ref _pollGate, 1, 0) != 0) return;
        try { await _refresh(false); }
        finally { Interlocked.Exchange(ref _pollGate, 0); }
    }

    void SnapToDockedEdge()
    {
        var wa = WorkArea();
        var width = ActualWidth > 0 ? ActualWidth : Width;
        var height = ActualHeight > 0 ? ActualHeight : (double.IsNaN(Height) ? 420 : Height);
        Left = _dockedRight ? wa.Right - width : wa.Left;
        Top = double.IsNaN(Top)
            ? wa.Top + (wa.Height - height) / 2
            : Math.Max(wa.Top, Math.Min(Top, wa.Bottom - height));
    }

    void ClampIntoWorkArea()
    {
        if (double.IsNaN(Left) || double.IsNaN(Top)) return;
        var wa = WorkArea();
        if (wa.Width <= 0 || wa.Height <= 0) return;
        var width = ActualWidth > 0 ? ActualWidth : Width;
        var height = ActualHeight > 0 ? ActualHeight : (double.IsNaN(Height) ? 420 : Height);
        Left = Math.Max(wa.Left, Math.Min(Left, wa.Right - width));
        Top = Math.Max(wa.Top, Math.Min(Top, wa.Bottom - height));
    }

    Rect WorkArea()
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

    void ResolveSnapAfterDrag()
    {
        var wa = WorkArea();
        if (wa.Width <= 0) return;
        var width = ActualWidth > 0 ? ActualWidth : Width;
        var distLeft = Math.Abs(Left - wa.Left);
        var distRight = Math.Abs(wa.Right - (Left + width));
        if (distLeft <= SnapThreshold && distLeft <= distRight)
            DockToEdge(right: false);
        else if (distRight <= SnapThreshold)
            DockToEdge(right: true);
        else
        {
            _docked = false;
            Shell.CornerRadius = new CornerRadius(14);
            ClampIntoWorkArea();
        }
    }

    void Window_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragOrigin = e.GetPosition(this);
        _pressArmed = true;
        _dragged = false;
        _pendingColumn = FindColumnKey(e.OriginalSource as DependencyObject);
    }

    void Window_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_pressArmed) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _pressArmed = false;
            return;
        }
        var now = e.GetPosition(this);
        if (!_dragged && (Math.Abs(now.X - _dragOrigin.X) > 3 || Math.Abs(now.Y - _dragOrigin.Y) > 3))
        {
            _dragged = true;
            _docked = false;
            try { DragMove(); }
            catch (InvalidOperationException) { }
            _pressArmed = false;
            ResolveSnapAfterDrag();
        }
    }

    void Window_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_pressArmed && !_dragged)
        {
            if (!string.IsNullOrEmpty(_pendingColumn))
                _openColumn(_pendingColumn!);
            else
                _openMain();
        }
        _pressArmed = false;
        _dragged = false;
        _pendingColumn = null;
    }

    void RailRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string key })
            _pendingColumn = key;
    }

    static string? FindColumnKey(DependencyObject? current)
    {
        while (current != null)
        {
            if (current is FrameworkElement { Tag: string key } && !string.IsNullOrWhiteSpace(key))
                return key;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    void ToggleTheme_Click(object sender, RoutedEventArgs e) => ThemeManager.Toggle();
    void OpenMain_Click(object sender, RoutedEventArgs e) => _openMain();
    async void Refresh_Click(object sender, RoutedEventArgs e) => await _refresh(true);
    void DockLeft_Click(object sender, RoutedEventArgs e) => _dockLeft();
    void DockRight_Click(object sender, RoutedEventArgs e) => _dockRight();
}
