namespace WorkflowBoard;

public readonly record struct IssueTypeCounts(int All, int Bug, int Feat, int Chore, int Unclassified)
{
    public bool HasUnclassified => Unclassified > 0;
}

public sealed class IssueTypeGroup<T>
{
    public string Key { get; init; } = "";
    public string Title { get; init; } = "";
    public IReadOnlyList<T> Items { get; init; } = [];
    public int Count => Items.Count;
}

/// <summary>Pure type filter, counts, and grouping for the kanban list.</summary>
public static class IssueTypeBoard
{
    public const string All = "all";
    public const string Bug = "bug";
    public const string Feat = "feat";
    public const string Chore = "chore";
    public const string Unclassified = "unclassified";

    public static readonly string[] GroupOrder = [Bug, Feat, Chore, Unclassified];

    public static string NormalizeType(string? issueType)
    {
        var value = (issueType ?? "").Trim().ToLowerInvariant();
        return value is Bug or Feat or Chore ? value : "";
    }

    public static string GroupKey(string? issueType)
    {
        var type = NormalizeType(issueType);
        return type.Length == 0 ? Unclassified : type;
    }

    public static string DisplayName(string? issueType) => GroupKey(issueType) switch
    {
        Bug => "Bug",
        Feat => "功能",
        Chore => "杂项",
        _ => "未分类",
    };

    public static string NormalizeFilter(string? filter)
    {
        var value = (filter ?? All).Trim().ToLowerInvariant();
        return value is Bug or Feat or Chore or Unclassified ? value : All;
    }

    public static bool Matches(string? issueType, string? filter)
    {
        var selected = NormalizeFilter(filter);
        if (selected == All) return true;
        return GroupKey(issueType) == selected;
    }

    public static IssueTypeCounts Count(IEnumerable<string?> issueTypes)
    {
        var all = 0;
        var bug = 0;
        var feat = 0;
        var chore = 0;
        var unclassified = 0;
        foreach (var type in issueTypes)
        {
            all++;
            switch (GroupKey(type))
            {
                case Bug: bug++; break;
                case Feat: feat++; break;
                case Chore: chore++; break;
                default: unclassified++; break;
            }
        }
        return new IssueTypeCounts(all, bug, feat, chore, unclassified);
    }

    public static List<T> FilterAndSort<T>(
        IEnumerable<T> items,
        Func<T, string?> type,
        Func<T, string?> updatedAt,
        string? filter)
    {
        return items
            .Where(item => Matches(type(item), filter))
            .OrderByDescending(item => updatedAt(item) ?? "", StringComparer.Ordinal)
            .ToList();
    }

    public static List<IssueTypeGroup<T>> Group<T>(
        IEnumerable<T> items,
        Func<T, string?> type,
        Func<T, string?> updatedAt,
        bool groupByType)
    {
        var sorted = items
            .OrderByDescending(item => updatedAt(item) ?? "", StringComparer.Ordinal)
            .ToList();
        if (!groupByType)
        {
            return
            [
                new IssueTypeGroup<T>
                {
                    Key = All,
                    Title = "",
                    Items = sorted,
                },
            ];
        }

        var groups = new List<IssueTypeGroup<T>>();
        foreach (var key in GroupOrder)
        {
            var rows = sorted.Where(item => GroupKey(type(item)) == key).ToList();
            if (rows.Count == 0) continue;
            groups.Add(new IssueTypeGroup<T>
            {
                Key = key,
                Title = DisplayName(key == Unclassified ? "" : key),
                Items = rows,
            });
        }
        return groups;
    }
}
