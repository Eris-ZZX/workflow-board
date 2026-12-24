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
            Columns = columns,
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
}
