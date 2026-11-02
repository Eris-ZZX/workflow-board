// /api/board 响应模型（字段与服务端 board.js 输出一致，camelCase）。
// 仅映射本壳展示所需的字段；全量字段见 README「API」一节。

using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace WorkflowBoard;

public sealed class HealthInfo
{
    public bool Ok { get; set; }
    public List<string>? Repos { get; set; }
    public int Columns { get; set; }
    public bool TokenSet { get; set; }
    public string? TokenSource { get; set; }
    public bool Cached { get; set; }
    public long? CacheAgeMs { get; set; }
}

public sealed class BoardData
{
    public bool Ok { get; set; }
    public string? FetchedAt { get; set; }
    public int Total { get; set; }
    public string? Error { get; set; }
    public List<ColumnData>? Columns { get; set; }
}

public sealed class ColumnData
{
    public string? Key { get; set; }
    public string? Title { get; set; }
    public string? Label { get; set; }
    public List<IssueRow>? Rows { get; set; }
}

public sealed class IssueRow
{
    public string? Id { get; set; }
    public string? Repo { get; set; }
    public string? RepoName { get; set; }
    public string? Owner { get; set; }
    public string? RepoSlug { get; set; }
    public int Number { get; set; }
    public string? Title { get; set; }
    public string? Url { get; set; }
    public string? State { get; set; }
    public string? Wf { get; set; }
    public List<string>? Labels { get; set; }
    public List<string>? Assignees { get; set; }
    public string? UpdatedAt { get; set; }
    public string? CreatedAt { get; set; }
    public string? Task { get; set; }
    public string? Conclusion { get; set; }
    public string? DataNote { get; set; }

    /// <summary>服务端固定输出数字数组（<c>[62]</c>），用转换器容忍字符串写法。</summary>
    [JsonConverter(typeof(LinkedPrsConverter))]
    public List<int>? LinkedPRs { get; set; }
}

// —— 展示层视图模型（ColumnVm 见 ColumnVm.cs） ——

public sealed class CardVm
{
    public string Title { get; init; } = "";
    public string MetaText { get; init; } = "";
    public string Conclusion { get; init; } = "";
    public bool HasConclusion => !string.IsNullOrWhiteSpace(Conclusion);
    public string Url { get; init; } = "";
    public string ToolTipText => string.IsNullOrWhiteSpace(Conclusion) ? MetaText : Conclusion;
}

// —— 「配置跟踪仓」：GET/PUT /api/repos 与 GET /api/github/repos 的 DTO ——

/// <summary>GET / PUT /api/repos 的响应（只含配置字段，服务端不会回传 token）。</summary>
public sealed class TrackedReposResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public string? Hint { get; set; }
    public string? ConfigPath { get; set; }
    public int DoneClosedDays { get; set; }
    public bool Reloaded { get; set; }
    public List<string>? Added { get; set; }
    public List<string>? Removed { get; set; }
    public List<TrackedRepoItem>? Repos { get; set; }
}

public sealed class TrackedRepoItem
{
    public string? Id { get; set; }
    public string? Name { get; set; }
    public string? Owner { get; set; }
    public string? Repo { get; set; }
    public string? FullName { get; set; }
    public string? Path { get; set; }
    public List<string>? Labels { get; set; }
}

/// <summary>GET /api/github/repos 的分页结果；<c>tracked</c> 由服务端按 repos.yaml 标注。</summary>
public sealed class GithubRepoListResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public string? Hint { get; set; }
    public string? Q { get; set; }
    public int Page { get; set; }
    public int PerPage { get; set; }
    public int Total { get; set; }
    public int TrackedCount { get; set; }
    public bool HasMore { get; set; }
    public List<GithubRepoItem>? Items { get; set; }
}

public sealed class GithubRepoItem
{
    public string? Owner { get; set; }
    public string? Repo { get; set; }
    public string? FullName { get; set; }
    public string? Description { get; set; }
    public string? HtmlUrl { get; set; }
    public string? DefaultBranch { get; set; }
    public string? PushedAt { get; set; }
    public bool Private { get; set; }
    public bool Fork { get; set; }
    public bool Archived { get; set; }
    public bool Tracked { get; set; }
}

/// <summary>PUT /api/repos 请求体：只声明跟踪哪些仓（path/name 由服务端按既有配置保留）。</summary>
public sealed class ReposPutRequest
{
    public List<ReposPutItem> Repos { get; set; } = new();
}

public sealed class ReposPutItem
{
    public string Owner { get; set; } = "";
    public string Repo { get; set; } = "";
    public string? Name { get; set; }
}

/// <summary>
/// GET /api/cursor/spend。金额是美元；<c>Text</c> 为展开顶栏短文案。
/// 服务端不会在这个对象里放会话 cookie。
/// </summary>
public sealed class CursorSpendInfo
{
    public bool Ok { get; set; }
    public double? GrokBotSpend { get; set; }
    public double? CursorSpend { get; set; }
    /// <summary>Grok Bot + Cursor（含云端智能体）。圆环用它相对 <see cref="SpendLimit"/>。</summary>
    public double? TotalSpend { get; set; }
    public double? SpendLimit { get; set; }
    /// <summary>已用占限额的百分比。限额缺失时为 null。</summary>
    public double? Percent { get; set; }
    public string? Text { get; set; }
    public string? Error { get; set; }
    public string? Code { get; set; }
    public string? AsOf { get; set; }
}

/// <summary>GET /api/gateway/balances。每把网关 key 一个圆环，响应里没有 key 明文。</summary>
public sealed class GatewayBalances
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public string? Code { get; set; }
    public string? AsOf { get; set; }
    public List<GatewayBalanceItem>? Items { get; set; }
}

public sealed class GatewayBalanceItem
{
    public string? Id { get; set; }
    public string? Name { get; set; }
    public bool Ok { get; set; }
    public double? Remaining { get; set; }
    public double? Limit { get; set; }
    public double? Used { get; set; }
    public double? Percent { get; set; }
    public string? Error { get; set; }
    public string? Code { get; set; }
}