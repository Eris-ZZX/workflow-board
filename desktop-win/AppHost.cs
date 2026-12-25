using System.IO;
using System.Net.Http;
using WorkflowBoard.Core.Board;
using WorkflowBoard.Core.Secrets;
using WorkflowBoard.Core.Services;
using WorkflowBoard.Core.Spend;
using WorkflowBoard.Core.Workspace;

namespace WorkflowBoard;

/// <summary>In-process Core wiring for the unified WPF desktop.</summary>
public sealed class AppHost : IDisposable
{
    readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };
    int _refreshGate;

    public AppHost()
    {
        RepoRoot = WorkspacePaths.FindRepoRoot();
        ApplyEnvFile(Path.Combine(RepoRoot, ".env"));
        ReposYamlPath = WorkspacePaths.ReposYamlPath(RepoRoot);
        ServicesLocation = WorkspacePaths.ResolveServicesJson(RepoRoot);
        ServicesRoot = WorkspacePaths.ServicesRootDir(ServicesLocation);

        Secrets = new SecretStore(
            protector: new DpapiSecretProtector(),
            envFile: Path.Combine(RepoRoot, ".env"));
        GitHub = new GitHubClient(_http);
        Board = new BoardService(ReposYamlPath, GitHub);
        Spend = new CursorSpendClient(_http, Secrets);
        Gateway = new GatewayBalanceClient(_http, Secrets);
        Services = new ServiceRuntime(ServicesRoot, configPath: ServicesLocation.Path);
    }

    public string RepoRoot { get; }
    public string ReposYamlPath { get; }
    public ServicesJsonLocation ServicesLocation { get; private set; }
    public string ServicesRoot { get; private set; }
    public SecretStore Secrets { get; }
    public GitHubClient GitHub { get; }
    public BoardService Board { get; }
    public CursorSpendClient Spend { get; }
    public GatewayBalanceClient Gateway { get; }
    public ServiceRuntime Services { get; private set; }

    public string ServicesHint => ServicesLocation.MissingHint;

    public bool TryEnterRefresh() => Interlocked.CompareExchange(ref _refreshGate, 1, 0) == 0;

    public void ExitRefresh() => Interlocked.Exchange(ref _refreshGate, 0);

    public void ReloadServicesLocation()
    {
        ServicesLocation = WorkspacePaths.ResolveServicesJson(RepoRoot);
        ServicesRoot = WorkspacePaths.ServicesRootDir(ServicesLocation);
        Services = new ServiceRuntime(ServicesRoot, configPath: ServicesLocation.Path);
    }

    public void Dispose()
    {
        try { Services.Processes.OnShellExit(); } catch { /* never stop local services */ }
        _http.Dispose();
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
