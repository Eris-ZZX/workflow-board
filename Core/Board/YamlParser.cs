using System.Text.RegularExpressions;

namespace WorkflowBoard.Core.Board;

/// <summary>
/// Minimal YAML subset parser for repos.yaml.
/// Supports top-level scalars, block lists of maps, and nested scalar lists. Comments and blank lines are skipped.
/// </summary>
public static class YamlParser
{
    static readonly Regex TopBlock = new(@"^([A-Za-z_][A-Za-z0-9_]*):\s*$", RegexOptions.Compiled);
    static readonly Regex KeyValue = new(@"^([A-Za-z_][A-Za-z0-9_]*):(.*)$", RegexOptions.Compiled);

    public static YamlDocument Parse(string? text)
    {
        var root = new YamlDocument();
        string? block = null;
        Dictionary<string, object?>? item = null;
        string? listField = null;

        foreach (var raw in (text ?? "").Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
        {
            var line = StripComment(raw);
            if (string.IsNullOrWhiteSpace(line)) continue;
            var indent = LeadingSpaces(line);
            var content = line.Trim();

            if (indent == 0)
            {
                var blockMatch = TopBlock.Match(content);
                if (blockMatch.Success)
                {
                    block = blockMatch.Groups[1].Value;
                    if (!root.Lists.ContainsKey(block))
                        root.Lists[block] = new List<Dictionary<string, object?>>();
                    item = null;
                    listField = null;
                }
                else
                {
                    var kv = KeyValue.Match(content);
                    if (kv.Success)
                        root.Scalars[kv.Groups[1].Value.Trim()] = ParseScalar(kv.Groups[2].Value);
                    item = null;
                    listField = null;
                }
                continue;
            }

            if (indent == 2 && content.StartsWith("- ", StringComparison.Ordinal))
            {
                if (block != null && root.Lists.TryGetValue(block, out var list))
                {
                    var rest = content.Substring(2);
                    item = new Dictionary<string, object?>(StringComparer.Ordinal);
                    list.Add(item);
                    var kv = KeyValue.Match(rest);
                    if (kv.Success)
                    {
                        var v = ParseScalar(kv.Groups[2].Value);
                        if (v.Length == 0)
                        {
                            listField = kv.Groups[1].Value.Trim();
                            item[listField] = new List<string>();
                        }
                        else
                        {
                            item[kv.Groups[1].Value.Trim()] = v;
                            listField = null;
                        }
                    }
                    else
                    {
                        listField = null;
                        item["_scalar"] = ParseScalar(rest);
                    }
                }
                continue;
            }

            if (content.StartsWith("- ", StringComparison.Ordinal))
            {
                if (item != null && listField != null && item.TryGetValue(listField, out var nested) && nested is List<string> nestedList)
                    nestedList.Add(ParseScalar(content.Substring(2)));
                continue;
            }

            var field = KeyValue.Match(content);
            if (field.Success)
            {
                var keyName = field.Groups[1].Value.Trim();
                var v = ParseScalar(field.Groups[2].Value);
                if (item != null && indent >= 4)
                {
                    if (v.Length == 0)
                    {
                        listField = keyName;
                        item[keyName] = new List<string>();
                    }
                    else
                    {
                        item[keyName] = v;
                        listField = null;
                    }
                }
                else if (item == null)
                {
                    root.Scalars[keyName] = v;
                }
            }
        }

        return root;
    }

    public static string ParseScalar(string raw)
    {
        var s = raw.Trim();
        if (s.Length >= 2)
        {
            if (s[0] == '"' && s[s.Length - 1] == '"')
                return s.Substring(1, s.Length - 2).Replace("\\\"", "\"").Replace("\\\\", "\\");
            if (s[0] == '\'' && s[s.Length - 1] == '\'')
                return s.Substring(1, s.Length - 2).Replace("''", "'");
        }
        return s;
    }

    static int LeadingSpaces(string line)
    {
        var i = 0;
        while (i < line.Length && line[i] == ' ') i++;
        return i;
    }

    static string StripComment(string line)
    {
        var inDouble = false;
        var inSingle = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (inDouble)
            {
                if (ch == '\\') { i++; continue; }
                if (ch == '"') inDouble = false;
                continue;
            }
            if (inSingle)
            {
                if (ch == '\'') inSingle = false;
                continue;
            }
            if (ch == '"') { inDouble = true; continue; }
            if (ch == '\'') { inSingle = true; continue; }
            if (ch == '#' && i > 0 && line[i - 1] == ' ') return line.Substring(0, i);
        }
        return line;
    }
}

public sealed class YamlDocument
{
    public Dictionary<string, string> Scalars { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, List<Dictionary<string, object?>>> Lists { get; } = new(StringComparer.Ordinal);

    public string? Scalar(string key) => Scalars.TryGetValue(key, out var v) ? v : null;

    public List<Dictionary<string, object?>> List(string key) =>
        Lists.TryGetValue(key, out var list) ? list : new List<Dictionary<string, object?>>();
}
