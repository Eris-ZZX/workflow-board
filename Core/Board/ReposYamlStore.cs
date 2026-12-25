using System.Text.RegularExpressions;

namespace WorkflowBoard.Core.Board;

/// <summary>
/// Merge-write for repos.yaml: rewrite only the <c>repos:</c> block, keep comments, field order,
/// columns, doneClosedDays, and existing repo bodies (path/name/comments).
/// </summary>
public static class ReposYamlStore
{
    public static readonly string[] DefaultWfLabels =
        ["wf:backlog", "wf:doing", "wf:review", "wf:reviewed", "wf:blocked", "wf:done"];

    static readonly Regex TopKey = new(@"^([A-Za-z_][A-Za-z0-9_]*):(.*)$", RegexOptions.Compiled);
    static readonly Regex EntryStart = new(@"^( {2,4})- ", RegexOptions.Compiled);
    static readonly Regex Slug = new(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$", RegexOptions.Compiled);
    const int MaxNameLen = 60;

    public static List<DesiredRepo> NormalizeDesiredRepos(IEnumerable<object?>? input)
    {
        if (input is null) throw new BoardException("请求体 repos 必须是数组", 400);
        var items = input.ToList();
        if (items.Count == 0) throw new BoardException("至少保留一个跟踪仓（不能清空 repos）", 400);

        var desired = new List<DesiredRepo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < items.Count; i++)
        {
            var where = $"第 {i + 1} 项";
            if (items[i] is not IDictionary<string, object?> item && items[i] is not DesiredRepo)
            {
                if (items[i] is DesiredRepo ready)
                {
                    AddDesired(desired, seen, ready, where);
                    continue;
                }
                throw new BoardException($"{where}不是对象", 400);
            }

            DesiredRepo entry;
            if (items[i] is DesiredRepo dr)
            {
                entry = dr;
            }
            else
            {
                var dict = (IDictionary<string, object?>)items[i]!;
                entry = FromDict(dict, where);
            }
            AddDesired(desired, seen, entry, where);
        }

        if (desired.Count == 0) throw new BoardException("至少保留一个跟踪仓（去重后为空）", 400);
        return desired;
    }

    public static List<DesiredRepo> NormalizeDesiredRepos(IEnumerable<DesiredRepo> input) =>
        NormalizeDesiredRepos(input.Cast<object?>());

    static DesiredRepo FromDict(IDictionary<string, object?> item, string where)
    {
        var owner = item.TryGetValue("owner", out var o) && o is string os ? os.Trim() : "";
        var repo = item.TryGetValue("repo", out var r) && r is string rs ? rs.Trim() : "";
        var entry = new DesiredRepo { Owner = owner, Repo = repo };

        if (item.TryGetValue("id", out var idObj) && idObj is not null && Convert.ToString(idObj)?.Trim() is { Length: > 0 } id)
            entry.Id = id;
        if (item.TryGetValue("name", out var nameObj) && nameObj is not null && Convert.ToString(nameObj) != "")
        {
            if (nameObj is not string) throw new BoardException($"{where}的 name 必须是字符串", 400);
            entry.Name = ((string)nameObj).Trim();
        }
        if (item.TryGetValue("path", out var pathObj) && pathObj is not null && Convert.ToString(pathObj) != "")
        {
            if (pathObj is not string) throw new BoardException($"{where}的 path 必须是字符串", 400);
            entry.Path = ((string)pathObj).Trim();
        }
        return entry;
    }

    static void AddDesired(List<DesiredRepo> desired, HashSet<string> seen, DesiredRepo item, string where)
    {
        var owner = (item.Owner ?? "").Trim();
        var repo = (item.Repo ?? "").Trim();
        if (string.IsNullOrEmpty(owner) || !Slug.IsMatch(owner)) throw new BoardException($"{where}的 owner 非法", 400);
        if (string.IsNullOrEmpty(repo) || !Slug.IsMatch(repo)) throw new BoardException($"{where}的 repo 非法", 400);

        var key = $"{owner}/{repo}".ToLowerInvariant();
        if (!seen.Add(key)) return;

        var entry = new DesiredRepo { Owner = owner, Repo = repo, Key = key };
        if (!string.IsNullOrWhiteSpace(item.Id))
        {
            var id = item.Id!.Trim();
            if (!Slug.IsMatch(id)) throw new BoardException($"{where}的 id 非法", 400);
            entry.Id = id;
        }
        if (!string.IsNullOrEmpty(item.Name))
        {
            var name = item.Name!.Trim();
            if (name.Length > MaxNameLen) throw new BoardException($"{where}的 name 过长", 400);
            if (name.Length > 0) entry.Name = name;
        }
        if (!string.IsNullOrEmpty(item.Path))
        {
            var p = item.Path!.Trim();
            if (p.Length > 0) entry.Path = p;
        }
        desired.Add(entry);
    }

    public static List<TrackedRepoEntry> ParseTrackedEntries(string text)
    {
        var lines = SplitLines(text);
        var range = FindReposRange(lines);
        if (range is null) return new List<TrackedRepoEntry>();
        var (_, entries, _) = SplitEntries(lines.GetRange(range.Value.Start + 1, range.Value.End - range.Value.Start - 1));
        return entries.Select(ParseEntry).ToList();
    }

    public static MergeReposResult MergeReposYaml(string text, IReadOnlyList<DesiredRepo> desired)
    {
        var lines = SplitLines(text);
        var range = FindReposRange(lines);
        var existing = range is null ? new List<TrackedRepoEntry>() : ParseTrackedEntries(text);

        var desiredByKey = desired.ToDictionary(r => r.Key, StringComparer.OrdinalIgnoreCase);
        var kept = existing.Where(e => desiredByKey.ContainsKey(e.Key)).ToList();
        var keptKeys = kept.Select(e => e.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var removed = existing.Where(e => !desiredByKey.ContainsKey(e.Key)).Select(e => $"{e.Owner}/{e.Repo}").ToList();

        var usedIds = kept.Select(e => e.Id).Where(id => !string.IsNullOrEmpty(id)).ToHashSet(StringComparer.Ordinal);
        var added = new List<TrackedRepoEntry>();
        foreach (var want in desired)
        {
            if (keptKeys.Contains(want.Key)) continue;
            var id = want.Id ?? Slugify(want.Repo);
            if (usedIds.Contains(id))
            {
                var n = 2;
                while (usedIds.Contains($"{id}-{n}")) n++;
                id = $"{id}-{n}";
            }
            usedIds.Add(id);
            var name = want.Name ?? want.Repo;
            added.Add(new TrackedRepoEntry
            {
                Id = id,
                Owner = want.Owner,
                Repo = want.Repo,
                Key = want.Key,
                Leading = new List<string>(),
                Raw = BuildEntryLines(id, name, want.Owner, want.Repo, want.Path),
            });
        }

        var bodyLines = range is null
            ? new List<string>()
            : lines.GetRange(range.Value.Start + 1, range.Value.End - range.Value.Start - 1);
        var (prelude, _, tail) = SplitEntries(bodyLines);

        var block = new List<string> { "repos:" };
        var preludeLines = prelude.Where(l => l.Trim().Length > 0).ToList();
        if (preludeLines.Count > 0)
        {
            block.AddRange(preludeLines);
            block.Add("");
        }
        var allEntries = kept.Concat(added).ToList();
        for (var i = 0; i < allEntries.Count; i++)
            block.AddRange(RenderEntry(allEntries[i], i == 0));

        var after = range is null ? new List<string>() : lines.GetRange(range.Value.End, lines.Count - range.Value.End);
        var output = range is null
            ? InsertReposBlock(lines, block)
            : lines.GetRange(0, range.Value.Start).Concat(block).Concat(tail).Concat(after).ToList();

        var normalized = string.Join("\n", SeparateTopLevelKeys(output));
        normalized = Regex.Replace(normalized, @"\n{3,}", "\n\n");
        if (!normalized.EndsWith('\n')) normalized += "\n";
        return new MergeReposResult
        {
            Text = normalized,
            Added = added.Select(a => $"{a.Owner}/{a.Repo}").ToList(),
            Removed = removed,
        };
    }

    public static SaveReposResult Save(string filePath, IReadOnlyList<DesiredRepo> desired)
    {
        var original = File.ReadAllText(filePath);
        var merged = MergeReposYaml(original, desired);
        var check = ReposConfigLoader.LoadFromText(merged.Text);
        var wantKeys = desired.Select(r => r.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();
        var gotKeys = check.Repos.Select(r => $"{r.Owner}/{r.Repo}".ToLowerInvariant()).OrderBy(k => k, StringComparer.Ordinal).ToList();
        if (wantKeys.Count != gotKeys.Count || wantKeys.Where((k, i) => k != gotKeys[i]).Any())
            throw new BoardException("写回 repos.yaml 后校验失败（条目与请求不一致）");

        WriteAtomic(filePath, merged.Text);
        return new SaveReposResult
        {
            Text = merged.Text,
            Added = merged.Added,
            Removed = merged.Removed,
            Original = original,
        };
    }

    public static void WriteAtomic(string filePath, string text)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir ?? ".", $".{Path.GetFileName(filePath)}.{Compat.ProcessId}.{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}.tmp");
        File.WriteAllText(tmp, text);
        try
        {
            Compat.MoveOverwrite(tmp, filePath);
        }
        catch
        {
            try { File.Delete(tmp); } catch { /* ignore */ }
            throw;
        }
    }

    public static string YamlScalar(string? value)
    {
        var s = value ?? "";
        var plain = s.Length > 0
            && !char.IsWhiteSpace(s[0]) && !char.IsWhiteSpace(s[s.Length - 1])
            && !Regex.IsMatch(s, @"[:#""'\[\]{}&*!|>%@`,\t]")
            && s[0] != '-' && s[0] != '?';
        if (plain) return s;
        var sb = new System.Text.StringBuilder(s.Length + 2);
        sb.Append('"');
        foreach (var c in s)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                default: sb.Append(c); break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }

    public static string Slugify(string? value, string fallback = "repo")
    {
        var s = (value ?? "").ToLowerInvariant();
        s = Regex.Replace(s, @"[^a-z0-9._-]+", "-");
        s = Regex.Replace(s, @"-{2,}", "-");
        s = Regex.Replace(s, @"^[-.]+|[-.]+$", "");
        return string.IsNullOrEmpty(s) ? fallback : s;
    }

    static List<string> BuildEntryLines(string id, string name, string owner, string repo, string? path)
    {
        var lines = new List<string>
        {
            $"  # {owner}/{repo}（托盘「配置跟踪仓」添加）",
            $"  - id: {YamlScalar(id)}",
            $"    name: {YamlScalar(name)}",
            $"    owner: {YamlScalar(owner)}",
            $"    repo: {YamlScalar(repo)}",
        };
        if (!string.IsNullOrEmpty(path)) lines.Add($"    path: {YamlScalar(path)}");
        lines.Add("    labels:");
        foreach (var label in DefaultWfLabels) lines.Add($"      - {label}");
        return lines;
    }

    static List<string> RenderEntry(TrackedRepoEntry entry, bool isFirst)
    {
        var lines = new List<string>();
        if (!isFirst) lines.Add("");
        lines.AddRange(entry.Leading.Where(l => l.Trim().Length > 0));
        lines.AddRange(entry.Raw);
        return lines;
    }

    static TrackedRepoEntry ParseEntry((List<string> Leading, List<string> Raw) entry)
    {
        var doc = YamlParser.Parse("repos:\n" + string.Join("\n", entry.Raw) + "\n");
        var raw = doc.List("repos").FirstOrDefault() ?? new Dictionary<string, object?>();
        var owner = raw.TryGetValue("owner", out var o) ? Convert.ToString(o) ?? "" : "";
        var repo = raw.TryGetValue("repo", out var r) ? Convert.ToString(r) ?? "" : "";
        var id = raw.TryGetValue("id", out var i) ? Convert.ToString(i) ?? "" : "";
        return new TrackedRepoEntry
        {
            Owner = owner,
            Repo = repo,
            Id = id,
            Key = $"{owner}/{repo}".ToLowerInvariant(),
            Leading = entry.Leading,
            Raw = entry.Raw,
        };
    }

    static (int Start, int End)? FindReposRange(List<string> lines)
    {
        var start = lines.FindIndex(l => IsTopKey(l) && TopKey.Match(l).Groups[1].Value == "repos");
        if (start < 0) return null;
        var end = lines.Count;
        for (var i = start + 1; i < lines.Count; i++)
        {
            if (IsTopKey(lines[i])) { end = i; break; }
        }
        return (start, end);
    }

    static (List<string> Prelude, List<(List<string> Leading, List<string> Raw)> Entries, List<string> Tail)
        SplitEntries(List<string> bodyLines)
    {
        var prelude = new List<string>();
        var entries = new List<(List<string> Leading, List<string> Raw)>();
        List<string>? currentRaw = null;
        List<string>? currentLeading = null;
        var pending = new List<string>();

        foreach (var line in bodyLines)
        {
            if (EntryStart.IsMatch(line))
            {
                if (currentRaw != null)
                {
                    while (currentRaw.Count > 0 && IsBlankOrComment(currentRaw[currentRaw.Count - 1]))
                    {
                        pending.Insert(0, currentRaw[currentRaw.Count - 1]);
                        currentRaw.RemoveAt(currentRaw.Count - 1);
                    }
                }
                else if (entries.Count == 0)
                {
                    prelude.AddRange(pending);
                    pending.Clear();
                }
                currentLeading = pending;
                currentRaw = new List<string> { line };
                pending = new List<string>();
                entries.Add((currentLeading, currentRaw));
                continue;
            }

            if (currentRaw is null)
            {
                pending.Add(line);
                continue;
            }
            currentRaw.Add(line);
        }

        var tail = new List<string>();
        if (currentRaw != null)
        {
            while (currentRaw.Count > 0 && IsBlankOrComment(currentRaw[currentRaw.Count - 1]))
            {
                tail.Insert(0, currentRaw[currentRaw.Count - 1]);
                currentRaw.RemoveAt(currentRaw.Count - 1);
            }
        }
        else
        {
            tail.AddRange(pending);
        }

        return (prelude, entries, tail);
    }

    static List<string> SeparateTopLevelKeys(List<string> lines)
    {
        var output = new List<string>();
        foreach (var line in lines)
        {
            if (IsTopKey(line))
            {
                var i = output.Count;
                while (i > 0 && output[i - 1].StartsWith('#')) i--;
                if (i > 0 && output[i - 1].Trim().Length > 0) output.Insert(i, "");
            }
            output.Add(line);
        }
        while (output.Count > 0 && output[output.Count - 1].Trim().Length == 0) output.RemoveAt(output.Count - 1);
        return output;
    }

    static List<string> InsertReposBlock(List<string> lines, List<string> block)
    {
        var idx = lines.FindIndex(l => IsTopKey(l) && TopKey.Match(l).Groups[1].Value == "columns");
        if (idx < 0)
        {
            var head = lines.ToList();
            while (head.Count > 0 && head[head.Count - 1].Trim().Length == 0) head.RemoveAt(head.Count - 1);
            return head.Concat(new[] { "" }).Concat(block).Concat(new[] { "" }).ToList();
        }
        return lines.GetRange(0, idx).Concat(block).Concat(new[] { "" }).Concat(lines.GetRange(idx, lines.Count - idx)).ToList();
    }

    static bool IsBlankOrComment(string line)
    {
        var t = line.Trim();
        return t.Length == 0 || t.StartsWith('#');
    }

    static bool IsTopKey(string line) => line.Length > 0 && !char.IsWhiteSpace(line[0]) && TopKey.IsMatch(line);

    static List<string> SplitLines(string? text) =>
        (text ?? "").Replace("\r\n", "\n").Split('\n').ToList();
}
