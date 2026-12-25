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
    public string? Body { get; set; }
    public string IssueType { get; set; } = "";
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
        ["wf:backlog", "wf:doing", "wf:review", "wf:reviewed", "wf:blocked", "wf:done"];

    public const string DoneLabel = "wf:done";
    public const string ReviewedLabel = "wf:reviewed";
    public const string ReviewLabel = "wf:review";

    public static readonly ColumnConfig[] DefaultColumns =
    [
        new() { Key = "backlog", Title = "待开工", Label = "wf:backlog" },
        new() { Key = "doing", Title = "开发中", Label = "wf:doing" },
        new() { Key = "review", Title = "待审查", Label = "wf:review" },
        new() { Key = "reviewed", Title = "待验收", Label = "wf:reviewed" },
        new() { Key = "blocked", Title = "阻塞", Label = "wf:blocked" },
        new() { Key = "done", Title = "已完成", Label = "wf:done" },
    ];

    /// <summary>
    /// Exact wf:* match. <c>wf:reviewed</c> is never treated as <c>wf:review</c>.
    /// When several wf labels are present, the first hit in <see cref="WorkflowLabels"/> wins.
    /// </summary>
    public static string? ResolveWorkflowLabel(IEnumerable<string>? labels)
    {
        if (labels is null) return null;
        var set = new HashSet<string>(labels.Where(l => !string.IsNullOrEmpty(l)), StringComparer.Ordinal);
        foreach (var label in WorkflowLabels)
        {
            if (set.Contains(label)) return label;
        }
        return null;
    }

    static readonly HashSet<string> BugTypeLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        "bug", "type:bug",
    };

    static readonly HashSet<string> FeatTypeLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        "feat", "feature", "enhancement", "type:feat", "type:feature",
    };

    static readonly HashSet<string> ChoreTypeLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        "chore", "documentation", "docs", "refactor", "type:chore",
    };

    /// <summary>
    /// Normalize issue type labels. Matching is case-insensitive and trimmed.
    /// When several type labels are present, priority is bug &gt; feat &gt; chore.
    /// Unmatched labels return <c>""</c> (unclassified).
    /// </summary>
    public static string ResolveIssueType(IEnumerable<string>? labels)
    {
        if (labels is null) return "";
        var hasBug = false;
        var hasFeat = false;
        var hasChore = false;
        foreach (var raw in labels)
        {
            var label = (raw ?? "").Trim();
            if (label.Length == 0) continue;
            if (BugTypeLabels.Contains(label)) hasBug = true;
            else if (FeatTypeLabels.Contains(label)) hasFeat = true;
            else if (ChoreTypeLabels.Contains(label)) hasChore = true;
        }
        if (hasBug) return "bug";
        if (hasFeat) return "feat";
        if (hasChore) return "chore";
        return "";
    }

    public static bool IsIssueTypeLabel(string? label)
    {
        var value = (label ?? "").Trim();
        if (value.Length == 0) return false;
        return BugTypeLabels.Contains(value) || FeatTypeLabels.Contains(value) || ChoreTypeLabels.Contains(value);
    }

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
