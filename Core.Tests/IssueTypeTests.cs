using System.Text.Json;
using WorkflowBoard.Core.Board;

namespace WorkflowBoard.Core.Tests;

public class IssueTypeTests
{
    [Theory]
    [InlineData("bug", "bug")]
    [InlineData("type:bug", "bug")]
    [InlineData("feat", "feat")]
    [InlineData("feature", "feat")]
    [InlineData("enhancement", "feat")]
    [InlineData("type:feat", "feat")]
    [InlineData("type:feature", "feat")]
    [InlineData("chore", "chore")]
    [InlineData("documentation", "chore")]
    [InlineData("docs", "chore")]
    [InlineData("refactor", "chore")]
    [InlineData("type:chore", "chore")]
    public void ResolveIssueType_maps_known_aliases(string label, string expected)
    {
        Assert.Equal(expected, BoardConstants.ResolveIssueType([label]));
    }

    [Fact]
    public void ResolveIssueType_is_case_insensitive_and_trims()
    {
        Assert.Equal("bug", BoardConstants.ResolveIssueType(["  BUG  "]));
        Assert.Equal("feat", BoardConstants.ResolveIssueType([" Feature "]));
        Assert.Equal("chore", BoardConstants.ResolveIssueType(["Docs"]));
        Assert.Equal("bug", BoardConstants.ResolveIssueType([" TYPE:BUG "]));
    }

    [Fact]
    public void ResolveIssueType_prefers_bug_then_feat_then_chore()
    {
        Assert.Equal("bug", BoardConstants.ResolveIssueType(["chore", "feat", "bug"]));
        Assert.Equal("bug", BoardConstants.ResolveIssueType(["enhancement", "type:bug"]));
        Assert.Equal("feat", BoardConstants.ResolveIssueType(["docs", "feature"]));
        Assert.Equal("chore", BoardConstants.ResolveIssueType(["wf:doing", "refactor"]));
    }

    [Fact]
    public void ResolveIssueType_returns_empty_when_unclassified()
    {
        Assert.Equal("", BoardConstants.ResolveIssueType(null));
        Assert.Equal("", BoardConstants.ResolveIssueType([]));
        Assert.Equal("", BoardConstants.ResolveIssueType(["wf:doing", "help wanted"]));
        Assert.Equal("", BoardConstants.ResolveIssueType(["  "]));
    }

    [Fact]
    public void IsIssueTypeLabel_matches_aliases_only()
    {
        Assert.True(BoardConstants.IsIssueTypeLabel("bug"));
        Assert.True(BoardConstants.IsIssueTypeLabel(" TYPE:FEATURE "));
        Assert.True(BoardConstants.IsIssueTypeLabel("documentation"));
        Assert.False(BoardConstants.IsIssueTypeLabel("wf:doing"));
        Assert.False(BoardConstants.IsIssueTypeLabel("help wanted"));
        Assert.False(BoardConstants.IsIssueTypeLabel(null));
        Assert.False(BoardConstants.IsIssueTypeLabel(""));
    }

    [Fact]
    public void NormalizeIssue_fills_IssueType_and_keeps_original_labels()
    {
        var raw = new GitHubIssueRaw
        {
            Number = 56,
            Title = "typed",
            State = "open",
            Labels = ["wf:doing", " Feature ", "docs"],
            Body = "body",
        };
        var issue = BoardAggregator.NormalizeIssue(
            new RepoConfig { Id = "qe-workbench", Owner = "Eris-ZZX", Repo = "scq-ai-workbench" }, raw);
        Assert.Equal("feat", issue.IssueType);
        Assert.Equal(["wf:doing", " Feature ", "docs"], issue.Labels);

        var json = JsonSerializer.Serialize(issue, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("feat", doc.RootElement.GetProperty("issueType").GetString());
    }
}
