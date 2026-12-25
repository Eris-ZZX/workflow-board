using System.IO;
using System.Windows;
using WorkflowBoard.Core.Cli;
using WorkflowBoard.Core.Services;
using WorkflowBoard.Core.Workspace;

namespace WorkflowBoard;

public partial class App : Application
{
    AppHost? _host;
    SingleInstance? _instance;
    EdgeBarWindow? _edge;
    MainWindow? _main;
    TrayIcon? _tray;

    async void OnStartup(object sender, StartupEventArgs e)
    {
        System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
        var request = ServiceCli.Parse(e.Args);
        if (request.IsCli)
        {
            ConsoleAttach.Ensure();
            var code = RunCli(request);
            Shutdown(code);
            return;
        }

        if (!SingleInstance.TryAcquire(WakeMainWindow, out _instance))
        {
            Shutdown(0);
            return;
        }

        ThemeManager.Initialize();
        UiMotionPlayer.Install();
        _host = new AppHost();
        _main = new MainWindow(_host, HideMainToTray, OpenRepos, OpenSecrets, RefreshAllAsync);
        _edge = new EdgeBarWindow(
            _main.ViewModel,
            OpenMainBoard,
            OpenMainColumn,
            RefreshAllAsync,
            dockLeft: () => _edge?.DockToEdge(right: false),
            dockRight: () => _edge?.DockToEdge(right: true));
        _edge.Show();

        _tray = new TrayIcon(
            toggleVisible: ToggleEdgeBar,
            openMain: OpenMainBoard,
            openServices: OpenMainServices,
            dockLeft: () => _edge?.DockToEdge(right: false),
            dockRight: () => _edge?.DockToEdge(right: true),
            refresh: () => _ = RefreshAllAsync(force: true),
            configureRepos: OpenRepos,
            configureSecrets: OpenSecrets,
            exit: ExitDesktop,
            toggleAutoStart: ToggleAutoStart,
            toggleTheme: () => ThemeManager.Toggle());
        ThemeManager.Changed += () => _tray?.ApplyTheme();
        _tray.BindVisibilityLabel(() => _edge is { IsVisible: true } ? "隐藏贴边条" : "显示贴边条");
        _tray.SetDockState(true, _edge.DockedRight);

        await RefreshAllAsync(force: true);
    }

    void OnExit(object sender, ExitEventArgs e)
    {
        _tray?.Dispose();
        _instance?.Dispose();
        _host?.Dispose();
    }

    static int RunCli(CliRequest request)
    {
        var root = WorkspacePaths.FindRepoRoot();
        ApplyEnvFile(Path.Combine(root, ".env"));
        var loc = WorkspacePaths.ResolveServicesJson(root);
        var runtime = new ServiceRuntime(WorkspacePaths.ServicesRootDir(loc), configPath: loc.Path);
        var result = ServiceCli.Execute(request, runtime);
        if (!string.IsNullOrEmpty(result.Output))
            ConsoleAttach.WriteLine(result.Output);
        if (!loc.Exists && request.Command is CliCommand.TestOpen or CliCommand.Status or CliCommand.List)
            ConsoleAttach.WriteLine(loc.MissingHint);
        return result.ExitCode;
    }

    void WakeMainWindow()
    {
        Dispatcher.BeginInvoke(OpenMainBoard);
    }

    void OpenMainBoard()
    {
        if (_main is null) return;
        _main.ShowBoardTab();
        ShowMain();
    }

    void OpenMainColumn(string columnKey)
    {
        if (_main is null) return;
        _main.ShowBoardColumn(columnKey);
        ShowMain();
    }

    void OpenMainServices()
    {
        if (_main is null) return;
        _main.ShowServicesTab();
        ShowMain();
    }

    void ShowMain()
    {
        if (_main is null) return;
        _main.Show();
        _main.Activate();
        if (_main.WindowState == WindowState.Minimized)
            _main.WindowState = WindowState.Normal;
    }

    void HideMainToTray()
    {
        _main?.Hide();
    }

    void ToggleEdgeBar()
    {
        if (_edge is null) return;
        if (_edge.IsVisible) _edge.Hide();
        else
        {
            _edge.Show();
            _edge.SnapIfDocked();
        }
    }

    void OpenRepos()
    {
        if (_host is null || _main is null) return;
        ShowMain();
        _main.OpenRepoPicker();
    }

    void OpenSecrets()
    {
        if (_host is null || _main is null) return;
        ShowMain();
        _main.OpenSecrets();
    }

    void ToggleAutoStart()
    {
        AutoStart.Toggle();
    }

    async Task RefreshAllAsync(bool force)
    {
        if (_host is null) return;
        if (!_host.TryEnterRefresh()) return;
        try
        {
            await (_main?.RefreshAsync(force) ?? Task.CompletedTask);
            _edge?.RefreshFromHost();
            _tray?.SetDockState(_edge?.IsDocked ?? true, _edge?.DockedRight ?? true);
        }
        finally
        {
            _host.ExitRefresh();
        }
    }

    void ExitDesktop()
    {
        _edge?.AllowClose();
        _main?.AllowClose();
        _edge?.Close();
        _main?.Close();
        _host?.Services.Processes.OnShellExit();
        Shutdown(0);
    }

    static void ApplyEnvFile(string path)
    {
        if (!File.Exists(path)) return;
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line.Substring(0, eq).Trim();
            var value = line.Substring(eq + 1).Trim().Trim('"');
            if (key.Length == 0) continue;
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key)))
                Environment.SetEnvironmentVariable(key, value);
        }
    }
}
