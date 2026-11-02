using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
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
            Timeout = TimeSpan.FromSeconds(20),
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

    public Task<TrackedReposResponse> GetTrackedReposAsync(CancellationToken ct = default) =>
        SendJsonAsync<TrackedReposResponse>(HttpMethod.Get, "/api/repos", null, ct);

    public Task<GithubReposResponse> GetGithubReposAsync(string? query, int page, CancellationToken ct = default)
    {
        var path = "/api/github/repos?q=" + Uri.EscapeDataString(query ?? "") + "&page=" + page;
        return SendJsonAsync<GithubReposResponse>(HttpMethod.Get, path, null, ct);
    }

    public Task<TrackedReposResponse> SaveTrackedReposAsync(IReadOnlyList<RepoRef> repos, CancellationToken ct = default)
    {
        return SendJsonAsync<TrackedReposResponse>(HttpMethod.Put, "/api/repos", new { repos }, ct);
    }

    private async Task<T> SendJsonAsync<T>(HttpMethod method, string path, object? body, CancellationToken ct)
        where T : class
    {
        using var req = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            req.Content = new StringContent(
                JsonSerializer.Serialize(body, _json),
                Encoding.UTF8,
                "application/json");
        }

        HttpResponseMessage resp;
        try
        {
            resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException ex)
        {
            throw new RepoApiException("网络错误：请求超时", null, ex);
        }
        catch (HttpRequestException ex)
        {
            throw new RepoApiException("网络错误：无法连接看板服务", null, ex);
        }
        catch (Exception ex)
        {
            throw new RepoApiException("网络错误：无法连接看板服务", null, ex);
        }

        using (resp)
        {
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            T? parsed = null;
            try
            {
                parsed = JsonSerializer.Deserialize<T>(text, _json);
            }
            catch (JsonException)
            {
                parsed = null;
            }

            var error = ReadError(text);
            if (!resp.IsSuccessStatusCode)
                throw new RepoApiException(DescribeHttpFailure((int)resp.StatusCode, error), (int)resp.StatusCode);

            if (parsed is null)
                throw new RepoApiException("响应为空", (int)resp.StatusCode);

            if (parsed is TrackedReposResponse tracked && !tracked.Ok)
                throw new RepoApiException(string.IsNullOrWhiteSpace(tracked.Error) ? "服务返回 ok=false" : tracked.Error!, (int)resp.StatusCode);
            if (parsed is GithubReposResponse github && !github.Ok)
                throw new RepoApiException(string.IsNullOrWhiteSpace(github.Error) ? "服务返回 ok=false" : github.Error!, (int)resp.StatusCode);

            return parsed;
        }
    }

    private string? ReadError(string text)
    {
        try
        {
            var env = JsonSerializer.Deserialize<TrackedReposResponse>(text, _json);
            return string.IsNullOrWhiteSpace(env?.Error) ? null : env!.Error;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string DescribeHttpFailure(int status, string? error)
    {
        var detail = string.IsNullOrWhiteSpace(error) ? "服务返回 HTTP " + status : error!;
        return status switch
        {
            401 => "认证失败（401）：" + detail,
            400 or 413 => detail,
            _ => detail,
        };
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>拉取 / 反序列化失败；Message 可直接显示在顶栏。</summary>
public sealed class BoardFetchException : Exception
{
    public BoardFetchException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>跟踪仓接口失败。Message 可直接显示；<see cref="StatusCode"/> 为 HTTP 状态（网络错误时为空）。</summary>
public sealed class RepoApiException : Exception
{
    public int? StatusCode { get; }

    public RepoApiException(string message, int? statusCode = null, Exception? inner = null)
        : base(message, inner)
    {
        StatusCode = statusCode;
    }
}
