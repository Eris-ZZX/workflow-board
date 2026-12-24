using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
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

    bool _allowClose;
    int _serviceGate;
    int _logGate;
    string _lastLogKey = "";
    long _lastLogLength = -1;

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

        _serviceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _serviceTimer.Tick += (_, _) => RefreshServices();
        _logTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        _logTimer.Tick += (_, _) => RefreshLog();

        Loaded += async (_, _) =>
        {
            _serviceTimer.Start();
            _logTimer.Start();
            await RefreshAsync(force: true);
        };
        Closing += OnClosing;
        SourceInitialized += (_, _) => NativeMethods.ApplyLightChrome(new WindowInteropHelper(this).Handle);
        SyncChrome();
    }

    internal ShellViewModel ViewModel => _vm;

    internal void AllowClose() => _allowClose = true;

    internal void ShowBoardTab()
    {
        _vm.ShowBoard = true;
        SyncChrome();
    }

    internal void ShowServicesTab()
    {
        _vm.ShowBoard = false;
        SyncChrome();
        RefreshServices();
    }

    void SyncChrome()
    {
        BoardTabButton.Style = (Style)FindResource(_vm.ShowBoard ? "M3PillTabSelected" : "M3PillTab");
        ServicesTabButton.Style = (Style)FindResource(_vm.ShowServices ? "M3PillTabSelected" : "M3PillTab");
        FilterAllButton.Style = (Style)FindResource(_vm.FilterAll ? "M3FilterChipSelected" : "M3FilterChip");
        FilterRunningButton.Style = (Style)FindResource(_vm.FilterRunning ? "M3FilterChipSelected" : "M3FilterChip");
        FilterStartingButton.Style = (Style)FindResource(_vm.FilterStarting ? "M3FilterChipSelected" : "M3FilterChip");
        FilterStoppedButton.Style = (Style)FindResource(_vm.FilterStopped ? "M3FilterChipSelected" : "M3FilterChip");
        FilterErrorButton.Style = (Style)FindResource(_vm.FilterError ? "M3FilterChipSelected" : "M3FilterChip");
    }

    internal void OpenRepoPicker()
    {
        var win = new RepoPickerWindow(_host.Board, async () => await RefreshAsync(true)) { Owner = this };
        win.ShowDialog();
    }

    internal void OpenSecrets()
    {
        var win = new SecretsWindow(_host.Secrets, () =>
        {
            _host.Secrets.ClearCache();
            _host.Spend.ClearCache();
            _host.Gateway.ClearCache();
        }) { Owner = this };
        win.ShowDialog();
        _ = RefreshAsync(true);
    }

    internal async Task RefreshAsync(bool force)
    {
        try
        {
            _host.Board.Reload();
            var board = await _host.Board.GetBoardAsync(force, _cts.Token);
            _vm.ApplyBoard(board);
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
                _vm.LogLines.Clear();
                return;
            }
            var path = Path.Combine(_host.ServicesRoot, "logs", key + ".log");
            if (!File.Exists(path))
            {
                if (_lastLogKey != key)
                {
                    _vm.LogLines.Clear();
                    _vm.LogLines.Add(new LogLineVm { Text = "尚无日志文件 logs/" + key + ".log" });
                    _lastLogKey = key;
                    _lastLogLength = -1;
                }
                return;
            }

            var info = new FileInfo(path);
            if (_lastLogKey == key && info.Length == _lastLogLength) return;
            _lastLogKey = key;
            _lastLogLength = info.Length;

            string text;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(fs))
                text = reader.ReadToEnd();

            var lines = text.Replace("\r\n", "\n").Split('\n');
            var take = lines.Length > 400 ? lines[^400..] : lines;
            _vm.LogLines.Clear();
            foreach (var line in take)
            {
                _vm.LogLines.Add(new LogLineVm
                {
                    Text = line,
                    IsError = IsErrorLine(line),
                });
            }
            LogScroll.ScrollToEnd();
        }
        catch (Exception ex)
        {
            _vm.LogLines.Clear();
            _vm.LogLines.Add(new LogLineVm { Text = "日志读取失败：" + SafeMessage(ex), IsError = true });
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
    void BoardTab_Click(object sender, RoutedEventArgs e) => ShowBoardTab();
    void ServicesTab_Click(object sender, RoutedEventArgs e) => ShowServicesTab();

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
        var win = new ServiceEditorWindow(_host) { Owner = this };
        win.ShowDialog();
        _host.ReloadServicesLocation();
        RefreshServices();
    }

    void StartSelected_Click(object sender, RoutedEventArgs e)
    {
        var key = _vm.SelectedServiceKey;
        if (string.IsNullOrEmpty(key)) return;
        _host.Services.StartWithDeps(key);
        RefreshServices();
    }

    void StopSelected_Click(object sender, RoutedEventArgs e)
    {
        var key = _vm.SelectedServiceKey;
        if (string.IsNullOrEmpty(key)) return;
        _host.Services.StopWithDependents(key);
        RefreshServices();
    }

    void RestartSelected_Click(object sender, RoutedEventArgs e)
    {
        var key = _vm.SelectedServiceKey;
        if (string.IsNullOrEmpty(key)) return;
        _host.Services.RestartWithDeps(key);
        RefreshServices();
    }

    void ServiceCard_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string key })
        {
            _vm.SelectedServiceKey = key;
            _lastLogKey = "";
            RefreshLog();
        }
    }

    void IssueCard_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string url } && !string.IsNullOrWhiteSpace(url))
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "无法打开浏览器：" + SafeMessage(ex), "Workflow Board",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }

    void CopyLog_Click(object sender, RoutedEventArgs e)
    {
        var text = string.Join(Environment.NewLine, _vm.LogLines.Select(l => l.Text));
        try { Clipboard.SetText(text); }
        catch { /* clipboard can fail if locked */ }
    }

    void OpenLogDir_Click(object sender, RoutedEventArgs e)
    {
        var dir = Path.Combine(_host.ServicesRoot, "logs");
        try
        {
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "无法打开日志目录：" + SafeMessage(ex), "Workflow Board",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void ClearLog_Click(object sender, RoutedEventArgs e)
    {
        _vm.LogLines.Clear();
    }

    void ReloadLog_Click(object sender, RoutedEventArgs e)
    {
        _lastLogKey = "";
        _lastLogLength = -1;
        RefreshLog();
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
