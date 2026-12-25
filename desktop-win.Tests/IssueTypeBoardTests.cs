using WorkflowBoard;

namespace WorkflowBoard.Desktop.Tests;

public class IssueTypeBoardTests
{
    sealed record Row(string Id, string Type, string UpdatedAt);

    static readonly Row[] Sample =
    [
        new("a", "feat", "2026-12-24T10:00:00Z"),
        new("b", "bug", "2026-12-24T12:00:00Z"),
        new("c", "", "2026-12-24T09:00:00Z"),
        new("d", "chore", "2026-12-24T11:00:00Z"),
        new("e", "bug", "2026-12-24T08:00:00Z"),
        new("f", "feat", "2026-12-24T13:00:00Z"),
    ];

    [Fact]
    public void Count_reports_each_type_in_the_current_column()
    {
        var counts = IssueTypeBoard.Count(Sample.Select(r => r.Type));
        Assert.Equal(6, counts.All);
        Assert.Equal(2, counts.Bug);
        Assert.Equal(2, counts.Feat);
        Assert.Equal(1, counts.Chore);
        Assert.Equal(1, counts.Unclassified);
        Assert.True(counts.HasUnclassified);
    }

    [Fact]
    public void Filter_keeps_matching_type_and_sorts_by_updated_desc()
    {
        var bugs = IssueTypeBoard.FilterAndSort(Sample, r => r.Type, r => r.UpdatedAt, "bug");
        Assert.Equal(["b", "e"], bugs.Select(r => r.Id).ToArray());

        var all = IssueTypeBoard.FilterAndSort(Sample, r => r.Type, r => r.UpdatedAt, "all");
        Assert.Equal(["f", "b", "d", "a", "c", "e"], all.Select(r => r.Id).ToArray());

        var unclassified = IssueTypeBoard.FilterAndSort(Sample, r => r.Type, r => r.UpdatedAt, "unclassified");
        Assert.Equal(["c"], unclassified.Select(r => r.Id).ToArray());
    }

    [Fact]
    public void Group_orders_bug_feat_chore_unclassified_and_skips_empty()
    {
        var grouped = IssueTypeBoard.Group(Sample, r => r.Type, r => r.UpdatedAt, groupByType: true);
        Assert.Equal(["bug", "feat", "chore", "unclassified"], grouped.Select(g => g.Key).ToArray());
        Assert.Equal(["Bug", "功能", "杂项", "未分类"], grouped.Select(g => g.Title).ToArray());
        Assert.Equal(["b", "e"], grouped[0].Items.Select(r => r.Id).ToArray());
        Assert.Equal(["f", "a"], grouped[1].Items.Select(r => r.Id).ToArray());
        Assert.Equal(["d"], grouped[2].Items.Select(r => r.Id).ToArray());
        Assert.Equal(["c"], grouped[3].Items.Select(r => r.Id).ToArray());

        var noChore = Sample.Where(r => r.Type != "chore");
        var partial = IssueTypeBoard.Group(noChore, r => r.Type, r => r.UpdatedAt, groupByType: true);
        Assert.Equal(["bug", "feat", "unclassified"], partial.Select(g => g.Key).ToArray());
    }

    [Fact]
    public void Ungrouped_list_is_a_single_time_sorted_bucket()
    {
        var flat = IssueTypeBoard.Group(Sample, r => r.Type, r => r.UpdatedAt, groupByType: false);
        Assert.Single(flat);
        Assert.Equal("", flat[0].Title);
        Assert.Equal(["f", "b", "d", "a", "c", "e"], flat[0].Items.Select(r => r.Id).ToArray());
    }
}
