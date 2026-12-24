using WorkflowBoard.Core.Board;

namespace WorkflowBoard.Core.Tests;

public class ReposYamlTests
{
    [Fact]
    public void Parse_repo_yaml_includes_drawing_matcher_and_fixed_board_path()
    {
        var cfg = ReposConfigLoader.Load(Path.Combine(TestSupport.RepoRoot(), "repos.yaml"));
        Assert.Contains(cfg.Repos, r => r.Id == "drawing-reliability-matcher"
            && r.Owner == "Eris-ZZX"
            && r.Repo == "drawing-reliability-matcher"
            && r.Labels.SequenceEqual(BoardConstants.WorkflowLabels));
        var board = cfg.Repos.Single(r => r.Id == "workflow-board");
        Assert.Equal(@"D:\Users\vox1814\Desktop\AIspace\4.mini-app\workflow-board", board.Path);
        Assert.Equal(6, cfg.Columns.Count);
        Assert.Equal(new[] { "backlog", "doing", "review", "reviewed", "blocked", "done" }, cfg.Columns.Select(c => c.Key).ToArray());
        Assert.Equal(14, cfg.DoneClosedDays);
    }

    [Fact]
    public void Parse_fixture_yaml()
    {
        var cfg = ReposConfigLoader.Load(TestSupport.Fixture("repos.test.yaml"));
        Assert.Equal(2, cfg.Repos.Count);
        Assert.Equal("QE工作台", cfg.Repos[0].Name);
        Assert.Equal(6, cfg.Repos[0].Labels.Count);
    }

    [Fact]
    public void Merge_preserves_comments_columns_and_existing_bodies()
    {
        var original = File.ReadAllText(Path.Combine(TestSupport.RepoRoot(), "repos.yaml"));
        var desired = ReposYamlStore.NormalizeDesiredRepos(new[]
        {
            new DesiredRepo { Owner = "Eris-ZZX", Repo = "scq-ai-workbench" },
            new DesiredRepo { Owner = "Eris-ZZX", Repo = "PQE-platform" },
            new DesiredRepo { Owner = "Eris-ZZX", Repo = "workflow-board" },
            new DesiredRepo { Owner = "Eris-ZZX", Repo = "drawing-reliability-matcher" },
            new DesiredRepo { Owner = "Eris-ZZX", Repo = "brand-new", Name = "新仓" },
        });
        var merged = ReposYamlStore.MergeReposYaml(original, desired);
        var doc = YamlParser.Parse(merged.Text);
        Assert.Equal(new[] { "qe-workbench", "pqe-platform", "workflow-board", "drawing-reliability-matcher", "brand-new" },
            doc.List("repos").Select(r => Convert.ToString(r["id"])));
        Assert.Equal("14", doc.Scalar("doneClosedDays"));
        Assert.Equal(6, doc.List("columns").Count);
        Assert.Contains("# 通用工作流看板 — 多仓配置骨架", merged.Text);
        Assert.Contains(@"D:\\Users\\vox1814\\Desktop\\PQE-platform-20260818", merged.Text);
        Assert.Equal(new[] { "Eris-ZZX/brand-new" }, merged.Added);
        Assert.Empty(merged.Removed);
    }

    [Fact]
    public void Merge_new_repo_gets_default_labels_and_optional_path()
    {
        var desired = ReposYamlStore.NormalizeDesiredRepos(new[] { new DesiredRepo { Owner = "acme", Repo = "widgets" } });
        var merged = ReposYamlStore.MergeReposYaml("repos:\ncolumns:\n  - key: backlog\n    label: wf:backlog\n", desired);
        var doc = YamlParser.Parse(merged.Text);
        Assert.Single(doc.List("repos"));
        Assert.Equal("widgets", Convert.ToString(doc.List("repos")[0]["id"]));
        Assert.False(doc.List("repos")[0].ContainsKey("path"));
        Assert.Equal(BoardConstants.WorkflowLabels, (List<string>)doc.List("repos")[0]["labels"]!);
    }

    [Fact]
    public void Legacy_five_column_yaml_gains_reviewed_without_losing_order()
    {
        var cfg = ReposConfigLoader.LoadFromText("""
            repos:
              - id: a
                owner: acme
                repo: widgets
                labels:
                  - wf:backlog
            columns:
              - key: backlog
                title: 待办
                label: wf:backlog
              - key: doing
                title: 进行中
                label: wf:doing
              - key: review
                title: 评审中
                label: wf:review
              - key: done
                title: 已完成
                label: wf:done
              - key: blocked
                title: 阻塞
                label: wf:blocked
            """);
        Assert.Equal(new[] { "backlog", "doing", "review", "reviewed", "blocked", "done" }, cfg.Columns.Select(c => c.Key).ToArray());
        Assert.Equal("待开工", cfg.Columns[0].Title);
        Assert.Equal("待审查", cfg.Columns[2].Title);
        Assert.Equal("待验收", cfg.Columns[3].Title);
    }

    [Fact]
    public void Merge_remove_is_idempotent_and_keeps_remaining_raw()
    {
        var original = File.ReadAllText(Path.Combine(TestSupport.RepoRoot(), "repos.yaml"));
        var desired = ReposYamlStore.NormalizeDesiredRepos(new[]
        {
            new DesiredRepo { Owner = "Eris-ZZX", Repo = "scq-ai-workbench" },
            new DesiredRepo { Owner = "Eris-ZZX", Repo = "workflow-board" },
        });
        var once = ReposYamlStore.MergeReposYaml(original, desired);
        var twice = ReposYamlStore.MergeReposYaml(once.Text, desired);
        Assert.Contains("Eris-ZZX/PQE-platform", once.Removed);
        Assert.Contains("Eris-ZZX/drawing-reliability-matcher", once.Removed);
        Assert.Equal(once.Text, twice.Text);
        var doc = YamlParser.Parse(once.Text);
        Assert.Equal(new[] { "scq-ai-workbench", "workflow-board" }, doc.List("repos").Select(r => Convert.ToString(r["repo"])));
        Assert.Contains(@"D:\\Users\\vox1814\\Desktop\\AIspace\\4.mini-app\\workflow-board", once.Text);
    }

    [Fact]
    public void Merge_quotes_special_name()
    {
        var merged = ReposYamlStore.MergeReposYaml(
            "repos:\ncolumns:\n  - key: backlog\n    label: wf:backlog\n",
            ReposYamlStore.NormalizeDesiredRepos(new[] { new DesiredRepo { Owner = "acme", Repo = "x", Name = "A: b#c \"q\"" } }));
        Assert.Equal("A: b#c \"q\"", Convert.ToString(YamlParser.Parse(merged.Text).List("repos")[0]["name"]));
    }

    [Fact]
    public void Normalize_dedupes_case_insensitively_and_rejects_invalid()
    {
        var list = ReposYamlStore.NormalizeDesiredRepos(new[]
        {
            new DesiredRepo { Owner = "Eris-ZZX", Repo = "Workflow-Board" },
            new DesiredRepo { Owner = "eris-zzx", Repo = "workflow-board" },
        });
        Assert.Single(list);
        Assert.Equal("Eris-ZZX", list[0].Owner);

        Assert.Throws<BoardException>(() => ReposYamlStore.NormalizeDesiredRepos(Array.Empty<DesiredRepo>()));
        Assert.Throws<BoardException>(() => ReposYamlStore.NormalizeDesiredRepos(new[] { new DesiredRepo { Owner = "a b", Repo = "x" } }));
        Assert.Throws<BoardException>(() => ReposYamlStore.NormalizeDesiredRepos(new[] { new DesiredRepo { Owner = "a", Repo = "../etc" } }));
    }

    [Fact]
    public void Save_roundtrip_and_hot_reload()
    {
        var dir = TestSupport.TempDir();
        try
        {
            var file = Path.Combine(dir, "repos.yaml");
            File.Copy(Path.Combine(TestSupport.RepoRoot(), "repos.yaml"), file);
            var handler = new StubHandler(_ => StubHandler.Json(200, "[]"));
            using var http = new HttpClient(handler);
            var svc = new BoardService(file, new GitHubClient(http, () => "", () => "http://github.test"));
            Assert.Equal(4, svc.Config.Repos.Count);

            var saved = svc.SaveAndReload(ReposYamlStore.NormalizeDesiredRepos(new[]
            {
                new DesiredRepo { Owner = "Eris-ZZX", Repo = "workflow-board" },
                new DesiredRepo { Owner = "Eris-ZZX", Repo = "added-repo", Name = "新增" },
            }));
            Assert.Equal(new[] { "Eris-ZZX/added-repo" }, saved.Added);
            Assert.Equal(2, svc.Config.Repos.Count);
            Assert.Equal("added-repo", svc.Config.Repos[1].Repo);

            File.WriteAllText(file, """
                repos:
                  - id: only
                    name: 唯一
                    owner: acme
                    repo: widgets
                    labels:
                      - wf:backlog
                doneClosedDays: 7
                columns:
                  - key: backlog
                    title: 待办
                    label: wf:backlog
                """);
            var reloaded = svc.Reload();
            Assert.Single(reloaded.Repos);
            Assert.Equal("acme/widgets", $"{reloaded.Repos[0].Owner}/{reloaded.Repos[0].Repo}");
            Assert.Equal(7, reloaded.DoneClosedDays);
            Assert.Equal(6, reloaded.Columns.Count);
            Assert.Contains(reloaded.Columns, c => c.Key == "reviewed" && c.Label == "wf:reviewed");
        }
        finally { Directory.Delete(dir, true); }
    }
}
