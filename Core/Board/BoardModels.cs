namespace WorkflowBoard.Core.Board;

public sealed class RepoConfig
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Owner { get; set; } = "";
    public string Repo { get; set; } = "";
    public string? Path { get; set; }
    public List<string> Labels { get; set; } = new();
}

public sealed class ColumnConfig
{
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    public string Label { get; set; } = "";
}

public sealed class BoardConfig
{
    public List<RepoConfig> Repos { get; set; } = new();
    public List<ColumnConfig> Columns { get; set; } = new();
    public int DoneClosedDays { get; set; } = BoardConstants.DefaultDoneClosedDays;
}

public sealed class BoardIssue
{
    public string Id { get; set; } = "";
    public string Repo { get; set; } = "";
    public string RepoName { get; set; } = "";
    public string Owner { get; set; } = "";
    public string RepoSlug { get; set; } = "";
    public int Number { get; set; }
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public string State { get; set; } = "open";
    public List<string> Labels { get; set; } = new();
    public string? Wf { get; set; }
    public List<string> Assignees { get; set; } = new();
    public string? UpdatedAt { get; set; }
    public string? CreatedAt { get; set; }
    public string? ClosedAt { get; set; }
    public string? Task { get; set; }
    public string? Conclusion { get; set; }
    public string? DataNote { get; set; }
    public List<int> LinkedPRs { get; set; } = new();
}

public sealed class BoardColumn
{
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    public string Label { get; set; } = "";
    public List<BoardIssue> Rows { get; set; } = new();
}

public sealed class BoardSnapshot
{
    public bool Ok { get; set; } = true;
    public List<BoardColumn> Columns { get; set; } = new();
    public string FetchedAt { get; set; } = "";
    public int Total { get; set; }
    public bool Cached { get; set; }
}

public sealed class DesiredRepo
{
    public string Owner { get; set; } = "";
    public string Repo { get; set; } = "";
    public string Key { get; set; } = "";
    public string? Id { get; set; }
    public string? Name { get; set; }
    public string? Path { get; set; }
}

public sealed class MergeReposResult
{
    public string Text { get; set; } = "";
    public List<string> Added { get; set; } = new();
    public List<string> Removed { get; set; } = new();
}

public sealed class SaveReposResult
{
    public string Text { get; set; } = "";
    public List<string> Added { get; set; } = new();
    public List<string> Removed { get; set; } = new();
    public string Original { get; set; } = "";
}

public sealed class TrackedRepoEntry
{
    public string Owner { get; set; } = "";
    public string Repo { get; set; } = "";
    public string Id { get; set; } = "";
    public string Key { get; set; } = "";
    public List<string> Leading { get; set; } = new();
    public List<string> Raw { get; set; } = new();
}

public sealed class VisibleRepo
{
    public string Owner { get; set; } = "";
    public string Repo { get; set; } = "";
    public string FullName { get; set; } = "";
    public string Description { get; set; } = "";
    public bool Private { get; set; }
    public bool Fork { get; set; }
    public bool Archived { get; set; }
    public string HtmlUrl { get; set; } = "";
    public string? DefaultBranch { get; set; }
    public string? PushedAt { get; set; }
    public string? UpdatedAt { get; set; }
    public bool Tracked { get; set; }
}

public sealed class GitHubIssueRaw
{
    public int Number { get; set; }
    public string Title { get; set; } = "";
    public string? State { get; set; }
    public string? HtmlUrl { get; set; }
    public string? Body { get; set; }
    public string? UpdatedAt { get; set; }
    public string? CreatedAt { get; set; }
    public string? ClosedAt { get; set; }
    public bool IsPullRequest { get; set; }
    public List<string> Labels { get; set; } = new();
    public List<string> Assignees { get; set; } = new();
}

public static class BoardConstants
{
    public static readonly string[] WorkflowLabels =
        ["wf:backlog", "wf:doing", "wf:review", "wf:done", "wf:blocked"];

    public const string DoneLabel = "wf:done";
    public const int DefaultDoneClosedDays = 14;
    public const int BoardCacheTtlMs = 30_000;
    public const int RepoListTtlMs = 60_000;
}

public sealed class BoardException : Exception
{
    public int Status { get; }
    public string? RateLimit { get; }

    public BoardException(string message, int status = 500, string? rateLimit = null) : base(message)
    {
        Status = status;
        RateLimit = rateLimit;
    }
}
