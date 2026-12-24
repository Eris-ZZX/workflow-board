using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace WorkflowBoard;

/// <summary>
/// 看板 HTTP 客户端：从本机 board 服务拉 /api/board、/api/health。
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
            // 服务端冷路径要现解 DPAPI（实测 1.5–10s）再打上游 Dashboard（再 1–5s），
            // 20s 太紧会让「慢」直接显示成「拉不到」。放宽到 45s；
            // 真的挂了由 LoadBoardAsync 的三路全失败自愈逻辑兜底。
            Timeout = TimeSpan.FromSeconds(45),
        };
    }

    public static string DefaultBaseUrl =>
        Environment.GetEnvironmentVariable("WORKFLOW_BOARD_URL") ?? "http://localhost:3000";

    public HttpClient Http => _http;

    public Task<bool> IsHealthyAsync(TimeSpan timeout, CancellationToken ct = default) =>
        ServerProbe.IsHealthyAsync(_http, timeout, ct);

    /// <summary>
    /// 拉取并反序列化整板。失败时抛 <see cref="BoardFetchException"/>（带可读原因），
    /// 由调用方决定怎么展示——不返回「看起来成功」的空对象，避免界面误报已同步。
    /// </summary>
    public async Task<BoardData> GetBoardAsync(CancellationToken ct = default)
    {
        HttpResponseMessage resp;
        try
        {
            resp = await _http.GetAsync("/api/board", ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new BoardFetchException("连接服务失败", ex);
        }

        using (resp)
        {
            if (!resp.IsSuccessStatusCode)
                throw new BoardFetchException($"服务返回 HTTP {(int)resp.StatusCode}");

            try
            {
                var board = await resp.Content
                    .ReadFromJsonAsync<BoardData>(_json, ct)
                    .ConfigureAwait(false);

                if (board is null)
                    throw new BoardFetchException("响应为空");

                // 服务端把失败写进 ok=false（如限流），同样按失败处理。
                if (!board.Ok)
                    throw new BoardFetchException(
                        string.IsNullOrWhiteSpace(board.Error) ? "服务返回 ok=false" : board.Error!);

                return board;
            }
            catch (BoardFetchException)
            {
                throw;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // 含 JsonException：字段类型不符时带上字段路径，便于定位。
                throw new BoardFetchException("解析响应失败", ex);
            }
        }
    }

    /// <summary>
    /// 拉取花费三项。HTTP / 解析失败返回 <c>Ok=false</c>，不抛到看板同步路径，
    /// 以免花费故障把顶栏改成「已同步」或反过来拖垮看板。
    /// </summary>
    public async Task<CursorSpendInfo> GetSpendAsync(CancellationToken ct = default)
    {
        HttpResponseMessage resp;
        try
        {
            resp = await _http.GetAsync("/api/cursor/spend", ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return SpendFailure("花费拉取失败");
        }

        using (resp)
        {
            string text;
            try
            {
                text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                return SpendFailure("花费拉取失败");
            }

            CursorSpendInfo? spend = null;
            try
            {
                if (!string.IsNullOrWhiteSpace(text))
                    spend = JsonSerializer.Deserialize<CursorSpendInfo>(text, _json);
            }
            catch (JsonException)
            {
                spend = null;
            }

            if (spend is null)
                return SpendFailure("花费拉取失败");

            if (!resp.IsSuccessStatusCode || !spend.Ok)
            {
                return new CursorSpendInfo
                {
                    Ok = false,
                    Error = string.IsNullOrWhiteSpace(spend.Error) ? "花费拉取失败" : spend.Error,
                    Code = spend.Code,
                };
            }

            return spend;
        }
    }

    private static CursorSpendInfo SpendFailure(string message) => new()
    {
        Ok = false,
        Error = message,
    };

    /// <summary>
    /// 各网关 key 的剩余/上限/已用%。失败返回 <c>Ok=false</c>，不抛进看板同步路径。
    /// </summary>
    public async Task<GatewayBalances> GetGatewayBalancesAsync(CancellationToken ct = default)
    {
        HttpResponseMessage resp;
        try
        {
            resp = await _http.GetAsync("/api/gateway/balances", ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return GatewayFailure("网关余额拉取失败");
        }

        using (resp)
        {
            string text;
            try
            {
                text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                return GatewayFailure("网关余额拉取失败");
            }

            GatewayBalances? data = null;
            try
            {
                if (!string.IsNullOrWhiteSpace(text))
                    data = JsonSerializer.Deserialize<GatewayBalances>(text, _json);
            }
            catch (JsonException)
            {
                data = null;
            }

            if (data is null)
                return GatewayFailure("网关余额拉取失败");
            if (!resp.IsSuccessStatusCode || !data.Ok)
            {
                return new GatewayBalances
                {
                    Ok = false,
                    Error = string.IsNullOrWhiteSpace(data.Error) ? "网关余额拉取失败" : data.Error,
                    Code = data.Code,
                    Items = new(),
                };
            }
            return data;
        }
    }

    /// <summary>通知服务重读本机密钥文件。body 固定为空对象，不传任何密钥。</summary>
    public async Task<bool> ReloadSecretsAsync(CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/secrets/reload")
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json"),
            };
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static GatewayBalances GatewayFailure(string message) => new()
    {
        Ok = false,
        Error = message,
        Items = new(),
    };

    public void Dispose() => _http.Dispose();

    /// <summary>拉当前跟踪列表（GET /api/repos）。失败抛 <see cref="ReposApiException"/>。</summary>
    public Task<TrackedReposResponse> GetTrackedReposAsync(CancellationToken ct = default) =>
        SendAsync<TrackedReposResponse>(HttpMethod.Get, "/api/repos", null, ct);

    /// <summary>
    /// 写回跟踪列表（PUT /api/repos）。服务端合并写 repos.yaml 并热重载，
    /// 成功后无需重启 Node 即可用新仓刷新看板。
    /// </summary>
    public Task<TrackedReposResponse> PutTrackedReposAsync(ReposPutRequest request, CancellationToken ct = default) =>
        SendAsync<TrackedReposResponse>(HttpMethod.Put, "/api/repos", request, ct);

    /// <summary>
    /// 拉 token 可见的 GitHub 仓库（GET /api/github/repos）。q 为空时取第一页；
    /// page 从 1 开始；每页条数由服务端上限约束。
    /// </summary>
    public Task<GithubRepoListResponse> GetGithubReposAsync(
        string? query, int page, int perPage, CancellationToken ct = default)
    {
        var url = $"/api/github/repos?page={page}&perPage={perPage}";
        if (!string.IsNullOrWhiteSpace(query))
            url += "&q=" + Uri.EscapeDataString(query.Trim());
        return SendAsync<GithubRepoListResponse>(HttpMethod.Get, url, null, ct);
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string url, object? body, CancellationToken ct)
        where T : class
    {
        HttpResponseMessage resp;
        try
        {
            using var req = new HttpRequestMessage(method, url);
            if (body is not null) req.Content = JsonContent.Create(body, options: _json);
            resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ReposApiException("连接服务失败", null, ex);
        }

        using (resp)
        {
            string text;
            try
            {
                text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new ReposApiException(DescribeStatus(resp.StatusCode), (int)resp.StatusCode, ex);
            }

            if (!resp.IsSuccessStatusCode)
            {
                // 服务端的 4xx/5xx 都带 { ok:false, error, hint }，错误信息要能直接显示。
                throw new ReposApiException(
                    DescribeStatus(resp.StatusCode),
                    (int)resp.StatusCode,
                    null,
                    ServerError(text));
            }

            try
            {
                return JsonSerializer.Deserialize<T>(text, _json)
                       ?? throw new ReposApiException("响应为空", (int)resp.StatusCode);
            }
            catch (ReposApiException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new ReposApiException("解析响应失败", (int)resp.StatusCode, ex);
            }
        }
    }

    /// <summary>从错误响应体里抽出 error / hint（拿不到就返回 null，不把整段 HTML 抛给用户）。</summary>
    private static string? ServerError(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var parts = new List<string>();
            if (root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.String)
                parts.Add(err.GetString()!);
            if (root.TryGetProperty("hint", out var hint) && hint.ValueKind == JsonValueKind.String)
                parts.Add(hint.GetString()!);
            return parts.Count == 0 ? null : string.Join("；", parts);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>把 HTTP 状态翻译成可读原因（网络 / 401 / 校验失败等）。</summary>
    private static string DescribeStatus(System.Net.HttpStatusCode status) => (int)status switch
    {
        400 => "服务端校验失败（400）",
        401 => "未授权（401）：检查服务端 GITHUB_TOKEN",
        403 => "被拒绝（403）：可能是 token 权限或限流",
        404 => "接口不存在（404）：服务端版本过旧？",
        413 => "请求体过大（413）",
        500 => "服务端内部错误（500）",
        _ => $"服务返回 HTTP {(int)status}",
    };
}

/// <summary>拉取 / 反序列化失败；Message 可直接显示在顶栏。</summary>
public sealed class BoardFetchException : Exception
{
    public BoardFetchException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>/api/repos 与 /api/github/repos 的调用失败；Message 可直接显示。</summary>
public sealed class ReposApiException : Exception
{
    public ReposApiException(string message, int? statusCode = null, Exception? inner = null, string? serverError = null)
        : base(BuildMessage(message, serverError), inner)
    {
        StatusCode = statusCode;
    }

    public int? StatusCode { get; }

    private static string BuildMessage(string message, string? serverError) =>
        string.IsNullOrWhiteSpace(serverError) ? message : $"{message}：{serverError}";
}
