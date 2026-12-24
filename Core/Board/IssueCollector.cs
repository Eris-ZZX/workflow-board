namespace WorkflowBoard.Core.Board;

public sealed class IssueCollector
{
    readonly GitHubClient _github;

    public IssueCollector(GitHubClient github) => _github = github;

    public async Task<List<BoardIssue>> CollectAsync(
        BoardConfig config,
        bool enrichLinkedPRs = false,
        DateTimeOffset? now = null,
        Action<Exception, RepoConfig>? onClosedError = null,
        CancellationToken ct = default)
    {
        var all = new List<BoardIssue>();
        foreach (var repo in config.Repos)
        {
            var rows = await CollectRepoAsync(repo, config, enrichLinkedPRs, now, onClosedError, ct).ConfigureAwait(false);
            all.AddRange(rows);
        }
        return all;
    }

    public async Task<List<BoardIssue>> CollectRepoAsync(
        RepoConfig repo,
        BoardConfig config,
        bool enrichLinkedPRs,
        DateTimeOffset? now,
        Action<Exception, RepoConfig>? onClosedError,
        CancellationToken ct)
    {
        var labels = config.Columns.Select(c => c.Label).Where(l => !string.IsNullOrEmpty(l)).ToList();
        var rawOpen = await _github.FetchIssuesByLabelsAsync(repo.Owner, repo.Repo, labels, "open", 2, ct).ConfigureAwait(false);
        var openIssues = new List<BoardIssue>();
        foreach (var it in rawOpen)
        {
            var issue = BoardAggregator.NormalizeIssue(repo, it);
            if (enrichLinkedPRs) await EnrichAsync(repo, it, issue, ct).ConfigureAwait(false);
            openIssues.Add(issue);
        }

        var doneClosed = new List<BoardIssue>();
        try
        {
            var rawClosed = await _github.FetchIssuesByLabelsAsync(
                repo.Owner, repo.Repo, [BoardConstants.DoneLabel], "closed", 2, ct).ConfigureAwait(false);
            var closedIssues = new List<BoardIssue>();
            foreach (var it in rawClosed)
            {
                var issue = BoardAggregator.NormalizeIssue(repo, it);
                if (enrichLinkedPRs) await EnrichAsync(repo, it, issue, ct).ConfigureAwait(false);
                closedIssues.Add(issue);
            }
            doneClosed = BoardAggregator.SelectDoneClosed(closedIssues, config.DoneClosedDays, now ?? DateTimeOffset.UtcNow);
        }
        catch (Exception err)
        {
            onClosedError?.Invoke(err, repo);
        }

        return BoardAggregator.MergeIssues(openIssues, doneClosed);
    }

    async Task EnrichAsync(RepoConfig repo, GitHubIssueRaw raw, BoardIssue issue, CancellationToken ct)
    {
        try
        {
            var prs = await _github.FetchLinkedPRsAsync(repo.Owner, repo.Repo, raw.Number, ct).ConfigureAwait(false);
            issue.LinkedPRs = issue.LinkedPRs.Concat(prs).Distinct().ToList();
        }
        catch
        {
            // timeline enrichment is optional
        }
    }
}
