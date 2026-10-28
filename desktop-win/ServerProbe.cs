using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace WorkflowBoard;

/// <summary>
/// 启动时探测本机 board HTTP 服务（默认 localhost:3000 /api/health）。
/// 未起则从仓根拉起 `node --env-file-if-exists=.env server/index.js`（工作目录=仓根）。
/// 壳退出【不】杀该进程（默认保留，便于后续壳实例复用）。
/// </summary>
public static class ServerProbe
{
    /// <summary>仓库根：向上查找同时含 package.json 与 repos.yaml 的目录。</summary>
    public static string? RepoRoot { get; private set; } = FindRepoRoot();

    public static async Task<bool> IsHealthyAsync(HttpClient http, TimeSpan timeout, CancellationToken ct = default)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            using var resp = await http.GetAsync("/api/health", cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return false;
            await using var stream = await resp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token).ConfigureAwait(false);
            return doc.RootElement.TryGetProperty("ok", out var ok) && ok.GetBoolean();
        }
        catch
        {
            return false;
        }
    }

    /// <summary>确保服务可用。返回原因串：already-running / started / no-repo-root / spawn-failed:… / start-timeout。</summary>
    public static async Task<string> EnsureServerAsync(HttpClient http, CancellationToken ct = default)
    {
        if (await IsHealthyAsync(http, TimeSpan.FromSeconds(1.5), ct).ConfigureAwait(false))
            return "already-running";

        if (string.IsNullOrEmpty(RepoRoot)) return "no-repo-root";

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "node",
                Arguments = "--env-file-if-exists=.env server/index.js",
                WorkingDirectory = RepoRoot,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            // 不保留引用：壳退出（TreeNode 不再持有）时不会连带杀掉 server。
            Process.Start(psi);
        }
        catch (Exception ex)
        {
            return "spawn-failed:" + ex.Message;
        }

        for (var i = 0; i < 40; i++) // 最多 ~20s 等服务起来
        {
            if (await IsHealthyAsync(http, TimeSpan.FromSeconds(1), ct).ConfigureAwait(false))
                return "started";
            await Task.Delay(500, ct).ConfigureAwait(false);
        }
        return "start-timeout";
    }

    private static string? FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 10 && dir is not null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "package.json")) &&
                File.Exists(Path.Combine(dir.FullName, "repos.yaml")))
            {
                return dir.FullName;
            }
        }
        return null;
    }
}