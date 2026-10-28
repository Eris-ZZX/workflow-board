using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;

namespace WorkflowBoard;

/// <summary>
/// 看板 HTTP 客户端（占位骨架）：从本机 board 服务拉 /api/board、/api/health。
/// 默认 http://localhost:3000，可用环境变量 WORKFLOW_BOARD_URL 覆盖（如自定义 PORT 时）。
/// </summary>
public sealed class BoardClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public BoardClient(string baseUrl)
    {
        _http = new HttpClient
        {
            BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/"),
            Timeout = TimeSpan.FromSeconds(20),
        };
    }

    public static string DefaultBaseUrl =>
        Environment.GetEnvironmentVariable("WORKFLOW_BOARD_URL") ?? "http://localhost:3000";

    public HttpClient Http => _http;

    public Task<bool> IsHealthyAsync(TimeSpan timeout, CancellationToken ct = default) =>
        ServerProbe.IsHealthyAsync(_http, timeout, ct);

    public async Task<BoardData?> GetBoardAsync(CancellationToken ct = default)
    {
        var resp = await _http.GetAsync("/api/board", ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadFromJsonAsync<BoardData>(_json, ct).ConfigureAwait(false);
    }

    public void Dispose() => _http.Dispose();
}