using System.Text.RegularExpressions;

namespace WorkflowBoard.Core.Board;

public static class MarkdownParser
{
    static readonly Dictionary<string, string> SectionKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["任务"] = "task",
        ["task"] = "task",
        ["结论"] = "conclusion",
        ["conclusion"] = "conclusion",
        ["数据备注"] = "dataNote",
        ["备注"] = "dataNote",
        ["note"] = "dataNote",
    };

    static readonly Regex Heading = new(@"^#{1,6}\s+(.+?)\s*$", RegexOptions.Compiled);
    static readonly Regex PullLink = new(@"(?:pull|pulls)/(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Keyword = new(@"(?:close[sd]?|fix(?:es|ed)?|resolve[sd]?|关联|相关|pr|PR)(?:\s+#(\d+)|\s*[:：]\s*#(\d+))", RegexOptions.Compiled);
    static readonly Regex RelatedLine = new(@"^.*(?:关联|相关).*$", RegexOptions.Multiline | RegexOptions.Compiled);
    static readonly Regex HashNum = new(@"(?:^|[^#\w])#(\d+)\b", RegexOptions.Compiled);
    const int MaxPr = 8;

    public static (string? Task, string? Conclusion, string? DataNote) ExtractSections(string? body)
    {
        var text = body ?? "";
        string? task = null, conclusion = null, dataNote = null;
        string? current = null;
        var buf = new List<string>();

        void Flush()
        {
            if (current is null) return;
            var joined = string.Join("\n", buf).Trim();
            var value = joined.Length == 0 ? null : joined;
            if (current == "task") task = value;
            else if (current == "conclusion") conclusion = value;
            else if (current == "dataNote") dataNote = value;
        }

        foreach (var line in text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
        {
            var m = Heading.Match(line);
            if (m.Success)
            {
                Flush();
                var key = NormalizeHeading(m.Groups[1].Value);
                current = SectionKeys.TryGetValue(key, out var mapped) ? mapped : null;
                buf.Clear();
            }
            else if (current != null)
            {
                buf.Add(line);
            }
        }
        Flush();
        return (task, conclusion, dataNote);
    }

    public static string? Clamp(string? text, int maxLen = 2000)
    {
        if (text is null) return null;
        return text.Length > maxLen ? text.Substring(0, maxLen) + "…（已截断）" : text;
    }

    public static List<int> ExtractLinkedPRNumbers(string? body)
    {
        var text = body ?? "";
        var numbers = new HashSet<int>();
        foreach (Match m in PullLink.Matches(text))
            if (int.TryParse(m.Groups[1].Value, out var n) && n > 0) numbers.Add(n);
        foreach (Match m in Keyword.Matches(text))
        {
            var raw = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            if (int.TryParse(raw, out var n) && n > 0) numbers.Add(n);
        }
        foreach (Match lm in RelatedLine.Matches(text))
        {
            foreach (Match pm in HashNum.Matches(lm.Value))
                if (int.TryParse(pm.Groups[1].Value, out var n) && n > 0) numbers.Add(n);
        }
        return numbers.OrderBy(n => n).Take(MaxPr).ToList();
    }

    static string NormalizeHeading(string name) =>
        name.Trim().Replace("#", "").Replace("*", "").Replace("`", "").Trim().ToLowerInvariant();
}
