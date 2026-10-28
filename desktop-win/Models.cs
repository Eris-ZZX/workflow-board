// /api/board 响应模型（字段与服务端 board.js 输出一致，camelCase）。
// 仅映射本壳展示所需的字段；全量字段见 README「API」一节。

using System.Collections.Generic;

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
    public List<string>? LinkedPRs { get; set; }
}

// —— 展示层视图模型 ——

public sealed class ColumnVm
{
    public string Key { get; init; } = "";
    public string Title { get; init; } = "";
    public string CountText { get; init; } = "";
}

public sealed class CardVm
{
    public string Title { get; init; } = "";
    public string MetaText { get; init; } = "";
    public string Conclusion { get; init; } = "";
    public bool HasConclusion => !string.IsNullOrWhiteSpace(Conclusion);
    public string Url { get; init; } = "";
}