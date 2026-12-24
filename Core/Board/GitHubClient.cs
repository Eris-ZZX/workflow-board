using System.Net.Http.Headers;
using System.Text.Json;

namespace WorkflowBoard.Core.Board;

public sealed class GitHubClient
{
    readonly HttpClient _http;
    readonly Func<string> _token;
    readonly Func<string> _apiBase;

    public GitHubClient(HttpClient http, Func<string>? token = null, Func<string>? apiBase = null)
    {
        _http = http;
        _token = token ?? ReadTokenFromEnv;
        _apiBase = apiBase ?? (() => Environment.GetEnvironmentVariable("GITHUB_API") ?? "https://api.github.com");
    }

    public static string ReadTokenFromEnv() =>
        Environment.GetEnvironmentVariable("GITHUB_TOKEN")
        ?? Environment.GetEnvironmentVariable("GH_TOKEN")
        ?? "";

    public async Task<List<JsonElement>> GetAsync(string url, int maxPages = 5, int pageSize = 100, CancellationToken ct = default)
    {
        var output = new List<JsonElement>();
        for (var page = 1; page <= maxPages; page++)
        {
            var sep = url.Contains('?') ? "&" : "?";
            var target = $"{url}{sep}per_page={pageSize}&page={page}";
            using var req = new HttpRequestMessage(HttpMethod.Get, target);
            ApplyHeaders(req);
            using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
            {
                var body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                _ = body;
                throw new BoardException(
                    $"GitHub API {(int)res.StatusCode} {res.ReasonPhrase}: {url}",
                    (int)res.StatusCode,
                    res.Headers.TryGetValues("x-ratelimit-remaining", out var rl) ? rl.FirstOrDefault() : null);
            }

            await using var stream = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            var count = 0;
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    output.Add(item.Clone());
                    count++;
                }
            }
            else
            {
                output.Add(doc.RootElement.Clone());
                count = 1;
            }

            var link = res.Headers.TryGetValues("Link", out var links) ? string.Join(",", links) : "";
            if (!link.Contains("rel=\"next\"", StringComparison.Ordinal)) break;
            if (count < pageSize) break;
        }
        return output;
    }

    public async Task<List<GitHubIssueRaw>> FetchIssuesByLabelsAsync(
        string owner, string repo, IReadOnlyList<string> labels, string state = "open", int maxPages = 2, CancellationToken ct = default)
    {
        var labelList = labels.Count > 0 ? labels : new[] { "" };
        var byNumber = new Dictionary<int, GitHubIssueRaw>();
        foreach (var label in labelList)
        {
            var qs = string.IsNullOrEmpty(label)
                ? $"state={Uri.EscapeDataString(state)}"
                : $"state={Uri.EscapeDataString(state)}&labels={Uri.EscapeDataString(label)}";
            var url = $"{_apiBase().TrimEnd('/')}/repos/{owner}/{repo}/issues?{qs}";
            var arr = await GetAsync(url, maxPages, 100, ct).ConfigureAwait(false);
            foreach (var it in arr)
            {
                var parsed = ParseIssue(it);
                if (parsed is null || parsed.IsPullRequest) continue;
                byNumber.TryAdd(parsed.Number, parsed);
            }
        }
        return byNumber.Values.ToList();
    }

    public async Task<List<int>> FetchLinkedPRsAsync(string owner, string repo, int issueNumber, CancellationToken ct = default)
    {
        var url = $"{_apiBase().TrimEnd('/')}/repos/{owner}/{repo}/issues/{issueNumber}/timeline";
        var events = await GetAsync(url, 1, 100, ct).ConfigureAwait(false);
        var nums = new List<int>();
        var seen = new HashSet<int>();
        foreach (var ev in events)
        {
            if (!ev.TryGetProperty("event", out var evName) || evName.GetString() != "cross-referenced") continue;
            if (!ev.TryGetProperty("source", out var source) || !source.TryGetProperty("issue", out var src)) continue;
            if (!src.TryGetProperty("pull_request", out _)) continue;
            if (!src.TryGetProperty("number", out var numEl) || !numEl.TryGetInt32(out var n)) continue;
            if (seen.Add(n)) nums.Add(n);
        }
        return nums;
    }

    public async Task<List<VisibleRepo>> ListVisibleReposAsync(string? owner = null, int maxPages = 3, CancellationToken ct = default)
    {
        var token = _token();
        string url;
        if (!string.IsNullOrEmpty(token))
        {
            url = $"{_apiBase().TrimEnd('/')}/user/repos?affiliation=owner,collaborator,organization_member&sort=pushed&direction=desc";
        }
        else if (!string.IsNullOrWhiteSpace(owner))
        {
            url = $"{_apiBase().TrimEnd('/')}/users/{Uri.EscapeDataString(owner.Trim())}/repos?type=owner&sort=pushed&direction=desc";
        }
        else
        {
            throw new BoardException("未设置 token 且无可用的默认 owner，无法列出仓库", 400);
        }

        var raw = await GetAsync(url, maxPages, 100, ct).ConfigureAwait(false);
        return raw.Select(ToRepoSummary).Where(r => r != null).Cast<VisibleRepo>().ToList();
    }

    public static VisibleRepo? ToRepoSummary(JsonElement r)
    {
        if (r.ValueKind != JsonValueKind.Object) return null;
        var full = r.TryGetProperty("full_name", out var fn) ? fn.GetString() : null;
        if (string.IsNullOrEmpty(full)) return null;
        var parts = full.Split('/', 2);
        var owner = parts[0];
        var name = r.TryGetProperty("name", out var n) ? n.GetString() : (parts.Length > 1 ? parts[1] : "");
        if (string.IsNullOrEmpty(owner) || string.IsNullOrEmpty(name)) return null;
        return new VisibleRepo
        {
            Owner = owner,
            Repo = name!,
            FullName = $"{owner}/{name}",
            Description = r.TryGetProperty("description", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() ?? "" : "",
            Private = r.TryGetProperty("private", out var p) && p.ValueKind == JsonValueKind.True,
            Fork = r.TryGetProperty("fork", out var f) && f.ValueKind == JsonValueKind.True,
            Archived = r.TryGetProperty("archived", out var a) && a.ValueKind == JsonValueKind.True,
            HtmlUrl = r.TryGetProperty("html_url", out var h) ? h.GetString() ?? $"https://github.com/{owner}/{name}" : $"https://github.com/{owner}/{name}",
            DefaultBranch = r.TryGetProperty("default_branch", out var db) && db.ValueKind == JsonValueKind.String ? db.GetString() : null,
            PushedAt = r.TryGetProperty("pushed_at", out var pa) && pa.ValueKind == JsonValueKind.String ? pa.GetString() : null,
            UpdatedAt = r.TryGetProperty("updated_at", out var ua) && ua.ValueKind == JsonValueKind.String ? ua.GetString() : null,
        };
    }

    public static GitHubIssueRaw? ParseIssue(JsonElement it)
    {
        if (it.ValueKind != JsonValueKind.Object) return null;
        if (!it.TryGetProperty("number", out var numEl) || !numEl.TryGetInt32(out var number)) return null;
        var labels = new List<string>();
        if (it.TryGetProperty("labels", out var labelsEl) && labelsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var l in labelsEl.EnumerateArray())
            {
                if (l.ValueKind == JsonValueKind.String) labels.Add(l.GetString() ?? "");
                else if (l.ValueKind == JsonValueKind.Object && l.TryGetProperty("name", out var ln))
                    labels.Add(ln.GetString() ?? "");
            }
        }
        var assignees = new List<string>();
        if (it.TryGetProperty("assignees", out var asEl) && asEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in asEl.EnumerateArray())
            {
                if (a.ValueKind == JsonValueKind.Object && a.TryGetProperty("login", out var login))
                    assignees.Add(login.GetString() ?? "");
            }
        }
        return new GitHubIssueRaw
        {
            Number = number,
            Title = it.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "",
            State = it.TryGetProperty("state", out var s) ? s.GetString() : "open",
            HtmlUrl = it.TryGetProperty("html_url", out var h) ? h.GetString() : null,
            Body = it.TryGetProperty("body", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString() : null,
            UpdatedAt = it.TryGetProperty("updated_at", out var u) ? u.GetString() : null,
            CreatedAt = it.TryGetProperty("created_at", out var c) ? c.GetString() : null,
            ClosedAt = it.TryGetProperty("closed_at", out var cl) && cl.ValueKind == JsonValueKind.String ? cl.GetString() : null,
            IsPullRequest = it.TryGetProperty("pull_request", out var pr) && pr.ValueKind is JsonValueKind.Object,
            Labels = labels,
            Assignees = assignees,
        };
    }

    void ApplyHeaders(HttpRequestMessage req)
    {
        req.Headers.UserAgent.ParseAdd("workflow-board/1.0");
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        req.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        var token = _token();
        if (!string.IsNullOrEmpty(token))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }
}
