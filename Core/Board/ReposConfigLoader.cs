using System.Text.RegularExpressions;

namespace WorkflowBoard.Core.Board;

public static class ReposConfigLoader
{
    public static BoardConfig Load(string filePath, string? doneClosedDaysEnv = null)
    {
        var raw = File.ReadAllText(filePath);
        return LoadFromText(raw, doneClosedDaysEnv);
    }

    public static BoardConfig LoadFromText(string raw, string? doneClosedDaysEnv = null)
    {
        var doc = YamlParser.Parse(raw);
        var columns = doc.List("columns").Select(c => new ColumnConfig
        {
            Key = Str(c, "key"),
            Title = FirstNonEmpty(Str(c, "title"), Str(c, "key")),
            Label = Str(c, "label"),
        }).ToList();

        var repos = doc.List("repos").Select(r => new RepoConfig
        {
            Id = Str(r, "id"),
            Name = FirstNonEmpty(Str(r, "name"), Str(r, "id")),
            Owner = Str(r, "owner"),
            Repo = Str(r, "repo"),
            Path = string.IsNullOrEmpty(Str(r, "path")) ? null : Str(r, "path"),
            Labels = r.TryGetValue("labels", out var labels) && labels is List<string> list
                ? list.ToList()
                : new List<string>(),
        }).ToList();

        return new BoardConfig
        {
            Repos = repos,
            Columns = EnsureWorkflowColumns(columns),
            DoneClosedDays = ResolveDoneClosedDays(doc.Scalar("doneClosedDays"), doneClosedDaysEnv),
        };
    }

    public static BoardConfig LoadChecked(string filePath, string? doneClosedDaysEnv = null)
    {
        var cfg = Load(filePath, doneClosedDaysEnv);
        if (cfg.Columns.Count == 0) throw new BoardException("repos.yaml 缺少 columns 定义");
        if (cfg.Repos.Count == 0) throw new BoardException("repos.yaml 缺少 repos 定义");
        foreach (var r in cfg.Repos)
        {
            if (string.IsNullOrEmpty(r.Owner) || string.IsNullOrEmpty(r.Repo))
                throw new BoardException($"repos.yaml 仓库配置缺 owner/repo: {(string.IsNullOrEmpty(r.Id) ? "(unnamed)" : r.Id)}");
        }
        return cfg;
    }

    public static int ResolveDoneClosedDays(string? yamlValue, string? envValue)
    {
        return ParseDoneClosedDays(envValue) ?? ParseDoneClosedDays(yamlValue) ?? BoardConstants.DefaultDoneClosedDays;
    }

    public static int? ParseDoneClosedDays(string? value)
    {
        if (value is null) return null;
        var text = value.Trim();
        if (!Regex.IsMatch(text, @"^\d+$")) return null;
        if (!int.TryParse(text, out var n) || n <= 0) return null;
        return n;
    }

    static string Str(Dictionary<string, object?> map, string key)
    {
        if (!map.TryGetValue(key, out var v) || v is null) return "";
        return Convert.ToString(v) ?? "";
    }

    static string FirstNonEmpty(string a, string b) => string.IsNullOrEmpty(a) ? b : a;

    internal static List<ColumnConfig> EnsureWorkflowColumns(List<ColumnConfig> columns)
    {
        if (columns.Count == 0)
            return BoardConstants.DefaultColumns.Select(CloneColumn).ToList();

        var byLabel = columns
            .Where(c => !string.IsNullOrEmpty(c.Label))
            .GroupBy(c => c.Label, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var output = new List<ColumnConfig>();
        foreach (var def in BoardConstants.DefaultColumns)
        {
            if (byLabel.TryGetValue(def.Label, out var existing))
            {
                output.Add(new ColumnConfig
                {
                    Key = string.IsNullOrEmpty(existing.Key) ? def.Key : existing.Key,
                    Title = CanonicalTitle(def.Key, existing.Title),
                    Label = def.Label,
                });
            }
            else
            {
                output.Add(CloneColumn(def));
            }
        }

        foreach (var extra in columns)
        {
            if (BoardConstants.WorkflowLabels.Contains(extra.Label)) continue;
            output.Add(extra);
        }
        return output;
    }

    static string CanonicalTitle(string key, string title)
    {
        if (string.IsNullOrWhiteSpace(title) || title is "待办" or "进行中" or "评审中")
        {
            return BoardConstants.DefaultColumns.First(c => c.Key == key).Title;
        }
        return title;
    }

    static ColumnConfig CloneColumn(ColumnConfig c) => new()
    {
        Key = c.Key,
        Title = c.Title,
        Label = c.Label,
    };
}
