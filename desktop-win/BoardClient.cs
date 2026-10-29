using System;
using System.Net.Http;
using System.Net.Http.Json;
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

    public void Dispose() => _http.Dispose();
}

/// <summary>拉取 / 反序列化失败；Message 可直接显示在顶栏。</summary>
public sealed class BoardFetchException : Exception
{
    public BoardFetchException(string message, Exception? inner = null) : base(message, inner) { }
}
