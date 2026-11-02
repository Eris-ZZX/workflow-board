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

// —— 跟踪仓选配（GET/PUT /api/repos、GET /api/github/repos）——

public sealed class TrackedRepoDto
{
    public string? Id { get; set; }
    public string? Name { get; set; }
    public string? Owner { get; set; }
    public string? Repo { get; set; }
    public string? FullName { get; set; }
    public string? Path { get; set; }
    public List<string>? Labels { get; set; }
}

public sealed class TrackedReposResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public List<TrackedRepoDto>? Repos { get; set; }
}

public sealed class GithubRepoDto
{
    public string? Owner { get; set; }
    public string? Repo { get; set; }
    public string? FullName { get; set; }
    public string? Description { get; set; }
    public bool Private { get; set; }
    public string? HtmlUrl { get; set; }
    public bool Tracked { get; set; }
}

public sealed class GithubReposResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public string? Q { get; set; }
    public int Page { get; set; }
    public int PerPage { get; set; }
    public bool HasMore { get; set; }
    public List<GithubRepoDto>? Repos { get; set; }
}

/// <summary>写回 <c>PUT /api/repos</c> 的一项。path 不传，由服务端保留旧值或留空。</summary>
public sealed class RepoRef
{
    public string Owner { get; set; } = "";
    public string Repo { get; set; } = "";
    public string? Name { get; set; }
}

public sealed class CardVm
{
    public string Title { get; init; } = "";
    public string MetaText { get; init; } = "";
    public string Conclusion { get; init; } = "";
    public bool HasConclusion => !string.IsNullOrWhiteSpace(Conclusion);
    public string Url { get; init; } = "";
    public string ToolTipText => string.IsNullOrWhiteSpace(Conclusion) ? MetaText : Conclusion;
}