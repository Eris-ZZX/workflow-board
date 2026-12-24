using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using WorkflowBoard.Core.Secrets;

namespace WorkflowBoard.Core.Spend;

public sealed class CursorSpendClient
{
    public const int DefaultTtlMs = 10 * 60 * 1000;
    public const int ErrorTtlMs = 60 * 1000;
    const string DashboardOrigin = "https://cursor.com";
    const int EventsPageSize = 200;
    const int EventsMaxPages = 10;
    static readonly HashSet<string> TransientCodes = new(StringComparer.Ordinal) { "upstream_error", "timeout" };

    readonly HttpClient _http;
    readonly SecretStore? _secrets;
    readonly Func<DateTimeOffset> _now;
    readonly object _gate = new();

    CacheEntry? _cache;
    LastGood? _lastGood;
    Task<CursorSpendSnapshot>? _inflight;
    string? _inflightKey;

    public CursorSpendClient(HttpClient http, SecretStore? secrets = null, Func<DateTimeOffset>? now = null)
    {
        _http = http;
        _secrets = secrets;
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public void ClearCache()
    {
        lock (_gate)
        {
            _cache = null;
            _lastGood = null;
            _inflight = null;
            _inflightKey = null;
        }
    }

    public async Task<CursorSpendSnapshot> GetAsync(
        string? token = null,
        int? ttlMs = null,
        bool force = false,
        string? origin = null,
        CancellationToken ct = default)
    {
        var resolved = token ?? await ResolveTokenAsync(ct).ConfigureAwait(false);
        resolved = (resolved ?? "").Trim();
        if (resolved.Length == 0)
            throw new CursorSpendException("未配置 CURSOR_SESSION_TOKEN", 503, "missing_token");
        if (resolved.IndexOfAny(['\r', '\n', ';']) >= 0)
            throw new CursorSpendException("CURSOR_SESSION_TOKEN 格式无效", 503, "invalid_token");

        var key = TokenKey(resolved);
        var now = _now();
        var ttl = ttlMs ?? CacheTtlMs();

        Task<CursorSpendSnapshot>? wait = null;
        lock (_gate)
        {
            if (!force && _cache != null && _cache.Key == key && (now - _cache.At).TotalMilliseconds < (_cache.TtlMs ?? ttl))
            {
                if (_cache.Error != null) throw _cache.Error;
                var hit = Clone(_cache.Value!);
                hit.Cached = true;
                return SecretScrubber.Scrub(hit, [resolved]);
            }
            if (!force && _inflight != null && _inflightKey == key && !_inflight.IsCompleted)
                wait = _inflight;
            else
            {
                _inflight = LoadAndCacheAsync(resolved, key, origin, ttl, ct);
                _inflightKey = key;
                wait = _inflight;
            }
        }
        try
        {
            return await wait!.ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                if (_inflight == wait)
                {
                    _inflight = null;
                    _inflightKey = null;
                }
            }
        }
    }

    async Task<CursorSpendSnapshot> LoadAndCacheAsync(string token, string key, string? origin, int ttl, CancellationToken ct)
    {
        try
        {
            var value = await LoadFreshWithRetryAsync(token, origin, ct).ConfigureAwait(false);
            var clean = SecretScrubber.Scrub(value, [token]);
            lock (_gate)
            {
                _cache = new CacheEntry { Key = key, At = _now(), Value = clean, TtlMs = ttl };
                _lastGood = new LastGood { Key = key, Value = clean };
            }
            var fresh = Clone(clean);
            fresh.Cached = false;
            return SecretScrubber.Scrub(fresh, [token]);
        }
        catch (CursorSpendException err)
        {
            var transient = TransientCodes.Contains(err.Code);
            lock (_gate)
            {
                if (transient && _lastGood != null && _lastGood.Key == key)
                {
                    var stale = Clone(_lastGood.Value);
                    stale.Cached = true;
                    stale.Stale = true;
                    stale = SecretScrubber.Scrub(stale, [token]);
                    _cache = new CacheEntry { Key = key, At = _now(), Value = stale, TtlMs = ErrorTtlMs };
                    return stale;
                }
                if (err.Code is not ("missing_token" or "invalid_token"))
                    _cache = new CacheEntry { Key = key, At = _now(), Error = err, TtlMs = ErrorTtlMs };
            }
            throw;
        }
    }

    async Task<CursorSpendSnapshot> LoadFreshWithRetryAsync(string token, string? origin, CancellationToken ct)
    {
        CursorSpendException? last = null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                return await LoadFreshAsync(token, origin, ct).ConfigureAwait(false);
            }
            catch (CursorSpendException ex) when (ex.Code == "session_expired")
            {
                throw;
            }
            catch (CursorSpendException ex) when (TransientCodes.Contains(ex.Code) && attempt == 0)
            {
                last = ex;
                await Task.Delay(200, ct).ConfigureAwait(false);
            }
        }
        throw last ?? new CursorSpendException("Cursor Spending 数据不可用");
    }

    async Task<CursorSpendSnapshot> LoadFreshAsync(string token, string? origin, CancellationToken ct)
    {
        var ctxOrigin = (origin ?? DashboardOriginEnv()).TrimEnd('/');
        var period = await DashboardPostAsync("/api/dashboard/get-current-period-usage", new { }, token, ctxOrigin, ct).ConfigureAwait(false);
        var billing = await TryPostAsync("/api/dashboard/get-current-billing-cycle", new { }, token, ctxOrigin, ct).ConfigureAwait(false);
        var hardLimit = await TryPostAsync("/api/dashboard/get-hard-limit", new { }, token, ctxOrigin, ct).ConfigureAwait(false);
        var window = ResolvePeriodWindow(period, billing, _now());
        var daily = await LoadDailySummariesAsync(token, ctxOrigin, window, ct).ConfigureAwait(false);
        var summary = daily.Summary;
        var source = "daily-spend";
        var complete = true;
        if (summary is null)
        {
            var events = await LoadEventSummaryAsync(token, ctxOrigin, window, ct).ConfigureAwait(false);
            if (events is null)
                throw new CursorSpendException("Cursor Spending 数据不可用");
            summary = events.Value.Summary;
            source = "usage-events";
            complete = events.Value.Complete;
        }
        return BuildSnapshot(summary, period, hardLimit, daily.Payloads, window, source, complete);
    }

    async Task<(SpendSummary? Summary, List<JsonElement> Payloads)> LoadDailySummariesAsync(
        string token, string origin, (long Start, long End) window, CancellationToken ct)
    {
        var payloads = new List<JsonElement>();
        foreach (var groupBy in new[] { 1, 2, 3, 4 })
        {
            var payload = await TryPostAsync("/api/dashboard/get-daily-spend-by-category", new
            {
                periodStartMs = window.Start,
                periodEndMs = window.End,
                groupBy,
                spendType = 3,
            }, token, origin, ct).ConfigureAwait(false);
            if (payload != null) payloads.Add(payload.Value);
        }
        return (ChooseDailySummary(payloads, window), payloads);
    }

    async Task<(SpendSummary Summary, bool Complete)?> LoadEventSummaryAsync(
        string token, string origin, (long Start, long End) window, CancellationToken ct)
    {
        var all = new List<JsonElement>();
        var complete = true;
        var total = int.MaxValue;
        for (var page = 1; page <= EventsMaxPages && all.Count < total; page++)
        {
            var payload = await TryPostAsync("/api/dashboard/get-filtered-usage-events", new
            {
                startDate = window.Start.ToString(CultureInfo.InvariantCulture),
                endDate = window.End.ToString(CultureInfo.InvariantCulture),
                page,
                pageSize = EventsPageSize,
            }, token, origin, ct).ConfigureAwait(false);
            if (payload is null)
            {
                if (page == 1) return null;
                complete = false;
                break;
            }
            var rows = EventRows(payload.Value);
            var reported = FirstNumber(payload.Value, "totalUsageEventsCount", "total_usage_events_count");
            if (reported != null) total = (int)reported.Value;
            all.AddRange(rows);
            if (rows.Count < EventsPageSize) break;
            if (page == EventsMaxPages && all.Count < total) complete = false;
        }
        return (SummarizeEvents(all), complete);
    }

    async Task<JsonElement> DashboardPostAsync(string path, object body, string token, string origin, CancellationToken ct)
    {
        HttpResponseMessage res;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, origin + path);
            req.Headers.TryAddWithoutValidation("Accept", "application/json");
            req.Headers.TryAddWithoutValidation("Origin", DashboardOrigin);
            req.Headers.TryAddWithoutValidation("Referer", DashboardOrigin + "/dashboard?tab=usage");
            req.Headers.TryAddWithoutValidation("Cookie", "WorkosCursorSessionToken=" + token);
            req.Headers.TryAddWithoutValidation("User-Agent", "workflow-board/1.0");
            req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(20));
            res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new CursorSpendException("Cursor Dashboard 请求失败", 502, "timeout");
        }
        catch
        {
            throw new CursorSpendException("Cursor Dashboard 请求失败", 502, "upstream_error");
        }

        using (res)
        {
            if ((int)res.StatusCode is >= 300 and < 400)
                throw new CursorSpendException("Cursor 会话已失效，请更新 CURSOR_SESSION_TOKEN", 401, "session_expired");

            var text = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            JsonElement? json = null;
            if (!string.IsNullOrEmpty(text))
            {
                try { json = JsonDocument.Parse(text).RootElement.Clone(); }
                catch { json = null; }
            }
            var upstreamError = json is { ValueKind: JsonValueKind.Object } obj && obj.TryGetProperty("error", out var errEl)
                ? errEl.GetString()
                : null;
            if (res.StatusCode == HttpStatusCode.Unauthorized || upstreamError is "not_authenticated" or "unauthorized")
                throw new CursorSpendException("Cursor 会话已失效，请更新 CURSOR_SESSION_TOKEN", 401, "session_expired");
            if (!res.IsSuccessStatusCode)
                throw new CursorSpendException($"Cursor Dashboard 返回 HTTP {(int)res.StatusCode}", 502, "upstream_error");
            if (json is null || json.Value.ValueKind != JsonValueKind.Object)
                throw new CursorSpendException("Cursor Dashboard 响应无法解析", 502, "upstream_error");
            return json.Value;
        }
    }

    async Task<JsonElement?> TryPostAsync(string path, object body, string token, string origin, CancellationToken ct)
    {
        try { return await DashboardPostAsync(path, body, token, origin, ct).ConfigureAwait(false); }
        catch (CursorSpendException ex) when (ex.Code == "session_expired") { throw; }
        catch { return null; }
    }

    async Task<string> ResolveTokenAsync(CancellationToken ct)
    {
        if (_secrets is null)
            return (Environment.GetEnvironmentVariable("CURSOR_SESSION_TOKEN") ?? "").Trim();
        try
        {
            var secrets = await _secrets.GetAsync(ct: ct).ConfigureAwait(false);
            return (secrets.CursorSessionToken ?? "").Trim();
        }
        catch (SecretStoreException)
        {
            throw new CursorSpendException("本机密钥无法读取", 503, "secrets_unreadable");
        }
    }

    public static CursorSpendSnapshot BuildSnapshot(
        SpendSummary summary, JsonElement period, JsonElement? hardLimit, List<JsonElement> dailyPayloads,
        (long Start, long End) window, string source, bool complete)
    {
        var grok = DollarsFromCents(summary.GrokCents);
        var cursor = DollarsFromCents(summary.CursorCents);
        var limit = ExtractSpendLimit(period, hardLimit, dailyPayloads);
        var total = Math.Round((grok + cursor) * 100) / 100;
        var percent = UsedPercent(total, limit);
        return new CursorSpendSnapshot
        {
            Ok = true,
            GrokBotSpend = grok,
            CursorSpend = cursor,
            TotalSpend = total,
            SpendLimit = limit,
            Percent = percent,
            Text = FormatSpendText(grok, cursor, limit),
            AsOf = DateTimeOffset.UtcNow.UtcDateTime.ToString("o"),
            Period = new SpendPeriod
            {
                Start = DateTimeOffset.FromUnixTimeMilliseconds(window.Start).UtcDateTime.ToString("o"),
                End = DateTimeOffset.FromUnixTimeMilliseconds(window.End).UtcDateTime.ToString("o"),
            },
            Source = source,
            Complete = complete,
            Cached = false,
        };
    }

    public static double? ExtractSpendLimit(JsonElement period, JsonElement? hardLimit, IEnumerable<JsonElement> dailyPayloads)
    {
        foreach (var payload in dailyPayloads)
        {
            var cents = FirstNumber(payload, "effectiveLimitCents", "effective_limit_cents");
            if (cents != null) return DollarsFromCents(cents.Value);
        }
        if (period.ValueKind == JsonValueKind.Object)
        {
            var slu = period.TryGetProperty("spendLimitUsage", out var a) ? a
                : period.TryGetProperty("spend_limit_usage", out var b) ? b : default;
            if (slu.ValueKind == JsonValueKind.Object)
            {
                var individual = FirstNumber(slu, "individualLimit", "individual_limit");
                if (individual != null) return DollarsFromCents(individual.Value);
                var pooled = FirstNumber(slu, "pooledLimit", "pooled_limit");
                if (pooled != null) return DollarsFromCents(pooled.Value);
            }
        }
        if (hardLimit is { ValueKind: JsonValueKind.Object } hl)
        {
            if (hl.TryGetProperty("noUsageBasedAllowed", out var no) && no.ValueKind == JsonValueKind.True
                && FirstNumber(hl, "hardLimit", "hard_limit", "hardLimitDollars") is null)
                return 0;
            var dollars = FirstNumber(hl, "hardLimit", "hard_limit", "hardLimitDollars", "hard_limit_dollars");
            if (dollars != null) return Math.Round(dollars.Value * 100) / 100;
        }
        return null;
    }

    public static (long Start, long End) ResolvePeriodWindow(JsonElement period, JsonElement? billingCycle, DateTimeOffset now)
    {
        return PeriodWindowFromBillingCycle(billingCycle)
            ?? PeriodWindowFromUsage(period)
            ?? (now.AddDays(-30).ToUnixTimeMilliseconds(), now.ToUnixTimeMilliseconds());
    }

    static (long Start, long End)? PeriodWindowFromBillingCycle(JsonElement? cycle)
    {
        if (cycle is not { ValueKind: JsonValueKind.Object } c) return null;
        return WindowFromFields(
            FirstPresent(c, "startDateEpochMillis", "start_date_epoch_millis", "startDate", "start"),
            FirstPresent(c, "endDateEpochMillis", "end_date_epoch_millis", "endDate", "end"));
    }

    static (long Start, long End)? PeriodWindowFromUsage(JsonElement period)
    {
        if (period.ValueKind != JsonValueKind.Object) return null;
        return WindowFromFields(
            FirstPresent(period, "billingCycleStart", "billing_cycle_start"),
            FirstPresent(period, "billingCycleEnd", "billing_cycle_end"));
    }

    static (long Start, long End)? WindowFromFields(JsonElement? startRaw, JsonElement? endRaw)
    {
        var start = ToMs(startRaw);
        var end = ToMs(endRaw);
        if (start != null && end != null && end > start) return (start.Value, end.Value);
        return null;
    }

    public static SpendSummary SummarizeDailyPayload(JsonElement payload, (long Start, long End)? window)
    {
        var summary = new SpendSummary();
        if (payload.ValueKind != JsonValueKind.Object) return summary;
        if (!payload.TryGetProperty("dailySpend", out var rows) && !payload.TryGetProperty("daily_spend", out rows))
            return summary;
        if (rows.ValueKind != JsonValueKind.Array) return summary;
        foreach (var row in rows.EnumerateArray())
        {
            if (!RowInPeriod(row, window)) continue;
            var kind = ClassifyCategory(FirstString(row, "category", "group", "name"));
            var cents = RowCents(row);
            if (kind is "ignore" or "spend-type") continue;
            summary.Rows++;
            summary.TotalCents += cents;
            if (kind is "grok-product" or "grok-model") summary.GrokCents += cents;
            else summary.CursorCents += cents;
            if (kind is "grok-product" or "cursor-product")
            {
                summary.ProductRows++;
                summary.ProductCents += cents;
            }
            else if (kind is "grok-model" or "cursor-model") summary.ModelRows++;
        }
        return summary;
    }

    public static SpendSummary? ChooseDailySummary(IEnumerable<JsonElement> payloads, (long Start, long End) window)
    {
        var parsed = payloads.Select(p => SummarizeDailyPayload(p, window)).Where(s => s.Rows > 0).ToList();
        var product = parsed.Where(s => s.ProductRows > 0).ToList();
        var pool = product.Count > 0 ? product : parsed.Where(s => s.ModelRows > 0 || s.TotalCents > 0).ToList();
        if (pool.Count == 0) return null;
        return pool.OrderByDescending(s => s.ProductRows).ThenByDescending(s => s.TotalCents).First();
    }

    public static string ClassifyCategory(string? name)
    {
        var raw = (name ?? "").Trim();
        var lower = raw.ToLowerInvariant();
        if (lower.Length == 0 || lower is "unknown" or "n/a") return "ignore";
        if (Regex.IsMatch(lower, @"^(included|on-?demand|usage[_\s-]?based|all|total|bonus|spend[_\s-]?type.*)$"))
            return "spend-type";
        var cloud = Regex.IsMatch(lower, @"cloud[\s_-]?agents?|background[\s_-]?agents?|云端智能体|云端代理");
        if (cloud) return "cursor-product";
        if (Regex.IsMatch(lower, @"grok[\s_-]?bot|\bgrokbot\b|\bsand\b|机器人")) return "grok-product";
        if (Regex.IsMatch(lower, @"^(cursor|cursor ide|ide|editor)$") || lower.StartsWith("cursor")) return "cursor-product";
        if (Regex.IsMatch(lower, @"^(grok-bot|sand)([-_]|$)")) return "grok-model";
        if (Regex.IsMatch(raw, @"^[a-z0-9][a-z0-9._:-]*$", RegexOptions.IgnoreCase)
            && (raw.Contains('-') || Regex.IsMatch(raw, @"^(composer|claude|gpt|gemini|grok|o\d|auto|default|vega|codex|sonnet|opus|haiku)", RegexOptions.IgnoreCase)))
            return "cursor-model";
        return "other";
    }

    public static SpendSummary SummarizeEvents(IEnumerable<JsonElement> events)
    {
        var summary = new SpendSummary();
        foreach (var ev in events)
        {
            var cents = EventCents(ev);
            summary.Rows++;
            summary.TotalCents += cents;
            summary.ModelRows++;
            if (IsGrokBotEvent(ev)) summary.GrokCents += cents;
            else summary.CursorCents += cents;
        }
        return summary;
    }

    static double EventCents(JsonElement ev)
    {
        var kind = FirstPresent(ev, "kind", "type");
        var kindText = kind?.ToString() ?? "";
        if (double.TryParse(kindText, out var kindNum) && kindNum is 5 or 6 or 10) return 0;
        if (Regex.IsMatch(kindText, "ERRORED|ABORTED|FREE_CREDIT|NO_CHARGE", RegexOptions.IgnoreCase)) return 0;
        if (ev.TryGetProperty("isChargeable", out var ic) && ic.ValueKind == JsonValueKind.False) return 0;
        if (ev.TryGetProperty("is_chargeable", out var ic2) && ic2.ValueKind == JsonValueKind.False) return 0;
        var charged = FirstNumber(ev, "chargedCents", "charged_cents");
        if (charged is > 0) return charged.Value;
        JsonElement usage = default;
        if (ev.TryGetProperty("tokenUsage", out var tu)) usage = tu;
        else if (ev.TryGetProperty("token_usage", out var tu2)) usage = tu2;
        var token = usage.ValueKind == JsonValueKind.Object ? FirstNumber(usage, "totalCents", "total_cents") ?? 0 : 0;
        var fee = FirstNumber(ev, "cursorTokenFee", "cursor_token_fee") ?? 0;
        if (token > 0 || fee > 0) return token + fee;
        return 0;
    }

    static bool IsCloudAgentEvent(JsonElement ev)
    {
        if (ev.TryGetProperty("cloudAgentId", out _) || ev.TryGetProperty("cloud_agent_id", out _)) return true;
        var surface = (FirstString(ev, "product", "clientType", "client_type", "surface", "service") ?? "").ToLowerInvariant();
        return Regex.IsMatch(surface, @"cloud[\s_-]?agent|background[\s_-]?agent|云端智能体");
    }

    static bool IsGrokBotEvent(JsonElement ev)
    {
        if (IsCloudAgentEvent(ev)) return false;
        var model = FirstString(ev, "model", "modelIntent", "model_intent") ?? "";
        if (Regex.IsMatch(model, @"^(grok-bot|sand)([-_]|$)", RegexOptions.IgnoreCase)) return true;
        var surface = (FirstString(ev, "product", "clientType", "client_type", "surface", "service") ?? "").ToLowerInvariant();
        if (surface.Length == 0) return false;
        if (Regex.IsMatch(surface, "cloud|云端")) return false;
        return Regex.IsMatch(surface, @"grok[\s_-]?bot|\bsand\b|机器人");
    }

    static List<JsonElement> EventRows(JsonElement payload)
    {
        foreach (var key in new[] { "usageEventsDisplay", "usage_events_display", "usageEvents", "usage_events" })
        {
            if (payload.TryGetProperty(key, out var rows) && rows.ValueKind == JsonValueKind.Array)
                return rows.EnumerateArray().Select(e => e.Clone()).ToList();
        }
        return new List<JsonElement>();
    }

    static bool RowInPeriod(JsonElement row, (long Start, long End)? window)
    {
        var ms = ToMs(FirstPresent(row, "day", "date", "timestamp"));
        if (ms is null) return true;
        if (window is null) return true;
        if (ms < window.Value.Start) return false;
        if (ms >= window.Value.End) return false;
        return true;
    }

    static double RowCents(JsonElement row) =>
        FirstNumber(row, "spendCents", "spend_cents", "costCents", "cost_cents", "totalCostCents", "total_cost_cents") ?? 0;

    public static double DollarsFromCents(double cents) => Math.Round(cents) / 100.0;

    public static string FormatUsd(double? dollars)
    {
        if (dollars is null || double.IsNaN(dollars.Value) || double.IsInfinity(dollars.Value)) return "—";
        var cents = (int)Math.Round(dollars.Value * 100);
        var sign = cents < 0 ? "-" : "";
        var abs = Math.Abs(cents);
        var whole = abs / 100;
        var frac = abs % 100;
        return frac == 0 ? $"{sign}${whole}" : $"{sign}${whole}.{frac:00}";
    }

    public static string FormatSpendText(double? grok, double? cursor, double? limit) =>
        $"Bot {FormatUsd(grok)} · Cursor {FormatUsd(cursor)} · 限 {FormatUsd(limit)}";

    public static double? UsedPercent(double? used, double? limit)
    {
        if (used is null || limit is null || limit <= 0) return null;
        return Math.Round(used.Value / limit.Value * 1000) / 10;
    }

    static string TokenKey(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant()[..16];

    static int CacheTtlMs()
    {
        var raw = Environment.GetEnvironmentVariable("SPEND_CACHE_TTL_MS");
        if (string.IsNullOrEmpty(raw)) return DefaultTtlMs;
        return int.TryParse(raw, out var n) && n >= 0 ? n : DefaultTtlMs;
    }

    static string DashboardOriginEnv() =>
        (Environment.GetEnvironmentVariable("CURSOR_DASHBOARD_ORIGIN") ?? DashboardOrigin).TrimEnd('/');

    static double? FirstNumber(JsonElement obj, params string[] keys)
    {
        if (obj.ValueKind != JsonValueKind.Object) return null;
        foreach (var key in keys)
        {
            if (!obj.TryGetProperty(key, out var raw)) continue;
            if (raw.ValueKind == JsonValueKind.Number && raw.TryGetDouble(out var n)) return n;
            if (raw.ValueKind == JsonValueKind.String && double.TryParse(raw.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var s))
                return s;
        }
        return null;
    }

    static string? FirstString(JsonElement obj, params string[] keys)
    {
        if (obj.ValueKind != JsonValueKind.Object) return null;
        foreach (var key in keys)
        {
            if (obj.TryGetProperty(key, out var raw) && raw.ValueKind == JsonValueKind.String)
                return raw.GetString();
        }
        return null;
    }

    static JsonElement? FirstPresent(JsonElement obj, params string[] keys)
    {
        if (obj.ValueKind != JsonValueKind.Object) return null;
        foreach (var key in keys)
        {
            if (obj.TryGetProperty(key, out var raw) && raw.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined)
                return raw;
        }
        return null;
    }

    static long? ToMs(JsonElement? value)
    {
        if (value is null) return null;
        var v = value.Value;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var n))
            return (long)(n < 1e12 ? n * 1000 : n);
        if (v.ValueKind != JsonValueKind.String) return null;
        var text = (v.GetString() ?? "").Trim();
        if (text.Length == 0) return null;
        if (Regex.IsMatch(text, @"^\d+$") && long.TryParse(text, out var parsed))
            return parsed < 1e12 ? parsed * 1000 : parsed;
        if (DateTimeOffset.TryParse(text, out var dto)) return dto.ToUnixTimeMilliseconds();
        return null;
    }

    static CursorSpendSnapshot Clone(CursorSpendSnapshot s) => new()
    {
        Ok = s.Ok,
        GrokBotSpend = s.GrokBotSpend,
        CursorSpend = s.CursorSpend,
        TotalSpend = s.TotalSpend,
        SpendLimit = s.SpendLimit,
        Percent = s.Percent,
        Text = s.Text,
        AsOf = s.AsOf,
        Period = s.Period is null ? null : new SpendPeriod { Start = s.Period.Start, End = s.Period.End },
        Source = s.Source,
        Complete = s.Complete,
        Cached = s.Cached,
        Stale = s.Stale,
        Error = s.Error,
        Code = s.Code,
    };

    sealed class CacheEntry
    {
        public string Key { get; set; } = "";
        public DateTimeOffset At { get; set; }
        public CursorSpendSnapshot? Value { get; set; }
        public CursorSpendException? Error { get; set; }
        public int? TtlMs { get; set; }
    }

    sealed class LastGood
    {
        public string Key { get; set; } = "";
        public CursorSpendSnapshot Value { get; set; } = new();
    }
}

public sealed class SpendSummary
{
    public double GrokCents { get; set; }
    public double CursorCents { get; set; }
    public int ProductRows { get; set; }
    public int ModelRows { get; set; }
    public double ProductCents { get; set; }
    public double TotalCents { get; set; }
    public int Rows { get; set; }
}
