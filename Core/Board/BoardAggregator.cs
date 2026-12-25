namespace WorkflowBoard.Core.Board;

public static class BoardAggregator
{
    public static BoardIssue NormalizeIssue(RepoConfig repoCfg, GitHubIssueRaw issue)
    {
        var labels = issue.Labels.Where(l => !string.IsNullOrEmpty(l)).ToList();
        var wf = BoardConstants.ResolveWorkflowLabel(labels);
        var sections = MarkdownParser.ExtractSections(issue.Body);
        return new BoardIssue
        {
            Id = $"{repoCfg.Id}#{issue.Number}",
            Repo = repoCfg.Id,
            RepoName = string.IsNullOrEmpty(repoCfg.Name) ? repoCfg.Id : repoCfg.Name,
            Owner = repoCfg.Owner,
            RepoSlug = repoCfg.Repo,
            Number = issue.Number,
            Title = (issue.Title ?? "").Trim(),
            Url = string.IsNullOrEmpty(issue.HtmlUrl)
                ? $"https://github.com/{repoCfg.Owner}/{repoCfg.Repo}/issues/{issue.Number}"
                : issue.HtmlUrl!,
            State = NormalizeState(issue.State),
            Labels = labels,
            Wf = wf,
            Assignees = issue.Assignees.Where(a => !string.IsNullOrEmpty(a)).ToList(),
            UpdatedAt = issue.UpdatedAt,
            CreatedAt = issue.CreatedAt,
            ClosedAt = issue.ClosedAt,
            Task = MarkdownParser.Clamp(sections.Task, 4000),
            Conclusion = MarkdownParser.Clamp(sections.Conclusion, 8000),
            DataNote = MarkdownParser.Clamp(sections.DataNote, 8000),
            Body = MarkdownParser.Clamp(issue.Body, 65536),
            IssueType = BoardConstants.ResolveIssueType(labels),
            LinkedPRs = MarkdownParser.ExtractLinkedPRNumbers(issue.Body),
        };
    }

    public static string NormalizeState(string? state) =>
        string.Equals(state, "closed", StringComparison.OrdinalIgnoreCase) ? "closed" : "open";

    public static bool IsClosedWithinWindow(BoardIssue issue, int days, DateTimeOffset now)
    {
        if (issue is null || string.IsNullOrEmpty(issue.ClosedAt)) return false;
        if (!DateTimeOffset.TryParse(issue.ClosedAt, out var closed)) return false;
        var windowDays = days > 0 ? days : BoardConstants.DefaultDoneClosedDays;
        return closed >= now.AddDays(-windowDays);
    }

    public static List<BoardIssue> SelectDoneClosed(IEnumerable<BoardIssue> closedIssues, int doneClosedDays, DateTimeOffset now)
    {
        return closedIssues.Where(it =>
        {
            if (it is null || it.State != "closed" || string.IsNullOrEmpty(it.ClosedAt)) return false;
            var hasDone = it.Labels.Contains(BoardConstants.DoneLabel) || it.Wf == BoardConstants.DoneLabel;
            return hasDone && IsClosedWithinWindow(it, doneClosedDays, now);
        }).ToList();
    }

    public static List<BoardIssue> MergeIssues(IEnumerable<BoardIssue> openIssues, IEnumerable<BoardIssue> doneClosedIssues)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var output = new List<BoardIssue>();
        foreach (var it in openIssues.Concat(doneClosedIssues))
        {
            if (it is null) continue;
            var key = string.IsNullOrEmpty(it.Id) ? $"{it.Repo}#{it.Number}" : it.Id;
            if (!seen.Add(key)) continue;
            output.Add(it);
        }
        return output;
    }

    public static BoardSnapshot BuildBoard(BoardConfig config, IEnumerable<BoardIssue> issues, DateTimeOffset? now = null)
    {
        var columns = (config.Columns.Count > 0
                ? config.Columns
                : BoardConstants.WorkflowLabels.Select(key => new ColumnConfig { Key = key, Title = key, Label = key }))
            .Select(c => new BoardColumn { Key = c.Key, Title = c.Title, Label = c.Label })
            .ToList();

        var colByLabel = columns.Where(c => !string.IsNullOrEmpty(c.Label)).ToDictionary(c => c.Label, c => c);
        bool IsDone(BoardColumn c) => c.Label == BoardConstants.DoneLabel || c.Key == "done";

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var issue in issues)
        {
            var isClosed = issue.State == "closed";
            if (isClosed && !issue.Labels.Contains(BoardConstants.DoneLabel)) continue;

            var key = string.IsNullOrEmpty(issue.Id) ? $"{issue.Repo}#{issue.Number}" : issue.Id;
            if (!seen.Add(key)) continue;

            BoardColumn? target = null;
            if (isClosed)
            {
                target = columns.FirstOrDefault(IsDone);
            }
            else
            {
                if (!string.IsNullOrEmpty(issue.Wf) && colByLabel.TryGetValue(issue.Wf!, out var byWf))
                    target = byWf;
                target ??= columns.FirstOrDefault(c => !string.IsNullOrEmpty(c.Label) && issue.Labels.Contains(c.Label));
            }
            target?.Rows.Add(issue);
        }

        foreach (var c in columns)
        {
            c.Rows.Sort((a, b) => string.CompareOrdinal(b.UpdatedAt ?? "", a.UpdatedAt ?? ""));
        }

        return new BoardSnapshot
        {
            Ok = true,
            Columns = columns,
            FetchedAt = (now ?? DateTimeOffset.UtcNow).UtcDateTime.ToString("o"),
            Total = seen.Count,
        };
    }
}
