using System.Net;
using System.Text.Json;
using WorkflowBoard.Core.Board;

namespace WorkflowBoard.Core.Tests;

public class BoardAggregatorTests
{
    [Fact]
    public void Done_column_includes_recent_closed_and_skips_out_of_window()
    {
        var config = ReposConfigLoader.Load(TestSupport.Fixture("repos.test.yaml"));
        var now = DateTimeOffset.Parse("2026-12-24T00:00:00Z");
        var issues = new[]
        {
            Issue("qe-workbench", 106, "open", "wf:done", now.AddDays(-4), null),
            Issue("qe-workbench", 107, "closed", "wf:done", now.AddDays(-3), now.AddDays(-3)),
            Issue("qe-workbench", 108, "closed", "wf:done", now.AddDays(-40), now.AddDays(-40)),
            Issue("pqe-platform", 201, "open", "wf:done", now.AddDays(-8), null),
            Issue("pqe-platform", 206, "closed", "wf:done", now.AddDays(-1), now.AddDays(-1)),
            Issue("pqe-platform", 207, "closed", "bug", now.AddDays(-2), now.AddDays(-2)),
            Issue("qe-workbench", 101, "open", "wf:doing", now.AddDays(-5), null),
        };
        var selectedClosed = BoardAggregator.SelectDoneClosed(issues.Where(i => i.State == "closed"), 14, now);
        var merged = BoardAggregator.MergeIssues(issues.Where(i => i.State == "open"), selectedClosed);
        var board = BoardAggregator.BuildBoard(config, merged, now);
        var done = board.Columns.Single(c => c.Key == "done").Rows.Select(r => r.Number).OrderBy(n => n).ToArray();
        Assert.Equal(new[] { 106, 107, 201, 206 }, done);
        Assert.DoesNotContain(108, done);
        Assert.DoesNotContain(207, done);
        Assert.All(board.Columns.Where(c => c.Key != "done").SelectMany(c => c.Rows), r => Assert.Equal("open", r.State));
    }

    [Fact]
    public void Six_states_classify_reviewed_separately_and_keep_column_order()
    {
        var config = ReposConfigLoader.Load(TestSupport.Fixture("repos.test.yaml"));
        Assert.Equal(BoardConstants.WorkflowLabels, config.Columns.Select(c => c.Label).ToArray());
        Assert.Equal(new[] { "待开工", "开发中", "待审查", "待验收", "阻塞", "已完成" }, config.Columns.Select(c => c.Title).ToArray());

        var now = DateTimeOffset.UtcNow;
        var issues = new[]
        {
            Issue("qe-workbench", 1, "open", "wf:backlog", now, null),
            Issue("qe-workbench", 2, "open", "wf:doing", now, null),
            Issue("qe-workbench", 3, "open", "wf:review", now, null),
            Issue("qe-workbench", 4, "open", "wf:reviewed", now, null),
            Issue("qe-workbench", 5, "open", "wf:blocked", now, null),
            Issue("qe-workbench", 6, "open", "wf:done", now, null),
        };
        var board = BoardAggregator.BuildBoard(config, issues, now);
        Assert.Equal(new[] { "backlog", "doing", "review", "reviewed", "blocked", "done" }, board.Columns.Select(c => c.Key).ToArray());
        Assert.Equal(1, board.Columns.Single(c => c.Key == "backlog").Rows.Single().Number);
        Assert.Equal(2, board.Columns.Single(c => c.Key == "doing").Rows.Single().Number);
        Assert.Equal(3, board.Columns.Single(c => c.Key == "review").Rows.Single().Number);
        Assert.Equal(4, board.Columns.Single(c => c.Key == "reviewed").Rows.Single().Number);
        Assert.Equal(5, board.Columns.Single(c => c.Key == "blocked").Rows.Single().Number);
        Assert.Equal(6, board.Columns.Single(c => c.Key == "done").Rows.Single().Number);
        Assert.DoesNotContain(board.Columns.Single(c => c.Key == "review").Rows, r => r.Number == 4);
        Assert.DoesNotContain(board.Columns.Single(c => c.Key == "backlog").Rows, r => r.Number == 4);
    }

    [Fact]
    public void Reviewed_label_is_not_classified_as_review_or_backlog()
    {
        Assert.Equal("wf:reviewed", BoardConstants.ResolveWorkflowLabel(["wf:reviewed"]));
        Assert.Equal("wf:review", BoardConstants.ResolveWorkflowLabel(["wf:review"]));
        Assert.Null(BoardConstants.ResolveWorkflowLabel(["wf:reviewer"]));
        var raw = new GitHubIssueRaw
        {
            Number = 9,
            Title = "ready",
            State = "open",
            Labels = ["wf:reviewed"],
        };
        var issue = BoardAggregator.NormalizeIssue(new RepoConfig { Id = "qe-workbench", Owner = "Eris-ZZX", Repo = "scq-ai-workbench" }, raw);
        Assert.Equal("wf:reviewed", issue.Wf);
    }

    [Fact]
    public void NormalizeIssue_keeps_body_and_existing_section_fields()
    {
        var body = "## 任务\n做三栏\n## 结论\n已完成\n## 数据备注\n无\n## 关联\nsee https://github.com/Eris-ZZX/workflow-board/pull/53";
        var raw = new GitHubIssueRaw
        {
            Number = 54,
            Title = "detail",
            State = "open",
            Labels = ["wf:doing"],
            Body = body,
        };
        var issue = BoardAggregator.NormalizeIssue(
            new RepoConfig { Id = "qe-workbench", Owner = "Eris-ZZX", Repo = "scq-ai-workbench" }, raw);
        Assert.Equal(body, issue.Body);
        Assert.Equal("做三栏", issue.Task);
        Assert.Equal("已完成", issue.Conclusion);
        Assert.Equal("无", issue.DataNote);
        Assert.Contains(53, issue.LinkedPRs);
        var json = JsonSerializer.Serialize(issue, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(body, doc.RootElement.GetProperty("body").GetString());
        Assert.Equal("做三栏", doc.RootElement.GetProperty("task").GetString());

        var huge = new string('x', 70000);
        var clamped = BoardAggregator.NormalizeIssue(
            new RepoConfig { Id = "qe-workbench", Owner = "Eris-ZZX", Repo = "scq-ai-workbench" },
            new GitHubIssueRaw { Number = 1, Title = "big", Body = huge });
        Assert.NotNull(clamped.Body);
        Assert.StartsWith(new string('x', 65536), clamped.Body);
        Assert.Contains("已截断", clamped.Body);
        Assert.True(clamped.Body!.Length < huge.Length);
    }

    [Fact]
    public void Multiple_wf_labels_pick_first_column_order()
    {
        var config = ReposConfigLoader.Load(TestSupport.Fixture("repos.test.yaml"));
        var issue = Issue("qe-workbench", 1, "open", "wf:doing", DateTimeOffset.UtcNow, null);
        issue.Labels = ["wf:review", "wf:doing"];
        issue.Wf = "wf:doing";
        var board = BoardAggregator.BuildBoard(config, [issue]);
        Assert.Single(board.Columns.Single(c => c.Key == "doing").Rows);
        Assert.Empty(board.Columns.Single(c => c.Key == "review").Rows);
    }

    [Fact]
    public async Task Collect_and_cache_30s_and_closed_failure_degrades()
    {
        var now = new DateTimeOffset(2026, 12, 24, 0, 0, 0, TimeSpan.Zero);
        var failClosed = false;
        var hits = 0;
        var handler = new StubHandler(req =>
        {
            hits++;
            var url = req.RequestUri!.ToString();
            if (failClosed && url.Contains("state=closed"))
                return StubHandler.Json(500, "{\"message\":\"closed fail\"}");
            return StubHandler.Json(200, IssuesJson(url, now));
        });
        using var http = new HttpClient(handler);
        var github = new GitHubClient(http, () => "", () => "http://github.test");
        var dir = TestSupport.TempDir();
        try
        {
            var yaml = Path.Combine(dir, "repos.yaml");
            File.Copy(TestSupport.Fixture("repos.test.yaml"), yaml);
            var clock = now;
            var svc = new BoardService(yaml, github, () => clock);
            var first = await svc.GetBoardAsync();
            var done = first.Columns.Single(c => c.Key == "done").Rows.Select(r => r.Number).OrderBy(n => n).ToArray();
            Assert.Equal(new[] { 106, 107, 201, 206 }, done);
            var hitsAfterFirst = hits;
            clock = now.AddSeconds(10);
            var cached = await svc.GetBoardAsync();
            Assert.True(cached.Cached);
            Assert.Equal(hitsAfterFirst, hits);

            clock = now.AddSeconds(31);
            failClosed = true;
            var degraded = await svc.GetBoardAsync();
            Assert.Contains(degraded.Columns.Single(c => c.Key == "doing").Rows, r => r.Number == 101);
            Assert.DoesNotContain(degraded.Columns.Single(c => c.Key == "done").Rows, r => r.State == "closed");
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Visible_repos_trim_fields_and_never_include_token()
    {
        var handler = new StubHandler(req =>
        {
            Assert.Contains("Bearer", req.Headers.Authorization?.ToString() ?? req.Headers.ToString());
            var payload = """
                [{"full_name":"Eris-ZZX/workflow-board","name":"workflow-board","description":"board","private":false,"fork":false,"archived":false,"html_url":"https://github.com/Eris-ZZX/workflow-board","default_branch":"main","pushed_at":"2026-12-01T00:00:00Z","updated_at":"2026-12-01T00:00:00Z"}]
                """;
            return StubHandler.Json(200, payload);
        });
        using var http = new HttpClient(handler);
        var github = new GitHubClient(http, () => "ghp_TESTTOKEN_DO_NOT_LEAK", () => "http://github.test");
        var repos = await github.ListVisibleReposAsync("Eris-ZZX");
        Assert.Single(repos);
        var json = JsonSerializer.Serialize(repos);
        Assert.DoesNotContain("ghp_TESTTOKEN_DO_NOT_LEAK", json);
        Assert.DoesNotContain("Bearer", json);
        Assert.Equal("Eris-ZZX/workflow-board", repos[0].FullName);
    }

    static BoardIssue Issue(string repo, int number, string state, string label, DateTimeOffset updated, DateTimeOffset? closed) => new()
    {
        Id = $"{repo}#{number}",
        Repo = repo,
        Number = number,
        State = state,
        Labels = [label],
        Wf = BoardConstants.WorkflowLabels.Contains(label) ? label : null,
        UpdatedAt = updated.UtcDateTime.ToString("o"),
        ClosedAt = closed?.UtcDateTime.ToString("o"),
    };

    static string IssuesJson(string url, DateTimeOffset now)
    {
        string Iso(int days) => now.AddDays(-days).UtcDateTime.ToString("o");
        object Mk(string repo, int n, string wf, string state, int updated, int? closed = null) => new
        {
            number = n,
            title = $"{repo} {n}",
            state,
            html_url = $"https://github.com/Eris-ZZX/{repo}/issues/{n}",
            labels = new[] { new { name = wf } },
            assignees = Array.Empty<object>(),
            body = $"## 任务\n任务 {n}\n## 结论\n结论 {n}",
            updated_at = Iso(updated),
            created_at = Iso(10),
            closed_at = closed is null ? null : Iso(closed.Value),
        };

        var repo = url.Contains("PQE-platform") ? "PQE-platform" : "scq-ai-workbench";
        var closed = url.Contains("state=closed");
        var label = QueryValue(url, "labels");
        var all = repo == "scq-ai-workbench"
            ? new[]
            {
                Mk(repo, 101, "wf:doing", "open", 5),
                Mk(repo, 106, "wf:done", "open", 4),
                Mk(repo, 107, "wf:done", "closed", 3, 3),
                Mk(repo, 108, "wf:done", "closed", 40, 40),
            }
            : new[]
            {
                Mk(repo, 201, "wf:done", "open", 8),
                Mk(repo, 206, "wf:done", "closed", 1, 1),
                Mk(repo, 207, "bug", "closed", 2, 2),
            };
        var filtered = all.Where(o =>
        {
            var json = JsonSerializer.SerializeToElement(o);
            var state = json.GetProperty("state").GetString();
            var labels = json.GetProperty("labels")[0].GetProperty("name").GetString();
            if (closed && state != "closed") return false;
            if (!closed && state != "open") return false;
            if (!string.IsNullOrEmpty(label) && labels != label) return false;
            return true;
        });
        return JsonSerializer.Serialize(filtered);
    }

    static string QueryValue(string url, string key)
    {
        var q = new Uri(url).Query.TrimStart('?');
        foreach (var part in q.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split('=', 2);
            if (kv[0] == key) return Uri.UnescapeDataString(kv.Length > 1 ? kv[1] : "");
        }
        return "";
    }
}
