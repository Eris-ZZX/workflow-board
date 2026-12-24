using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WorkflowBoard.Core.Secrets;

namespace WorkflowBoard.Core.Spend;

public sealed class GatewayBalanceClient
{
    public const int DefaultTtlMs = 10 * 60 * 1000;
    public const int ErrorTtlMs = 60 * 1000;
    const string DefaultOrigin = "https://www.shokzai.com";

    readonly HttpClient _http;
    readonly SecretStore? _secrets;
    readonly Func<DateTimeOffset> _now;
    readonly object _gate = new();

    CacheEntry? _cache;
    LastGood? _lastGood;
    Task<GatewayBalanceSnapshot>? _inflight;
    string? _inflightKey;

    public GatewayBalanceClient(HttpClient http, SecretStore? secrets = null, Func<DateTimeOffset>? now = null)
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

    public async Task<GatewayBalanceSnapshot> GetAsync(
        IReadOnlyList<SecretGatewayKey>? keys = null,
        int? ttlMs = null,
        bool force = false,
        string? origin = null,
        CancellationToken ct = default)
    {
        IReadOnlyList<SecretGatewayKey> resolved;
        if (keys != null) resolved = keys;
        else
        {
            if (_secrets is null) throw new SecretStoreException("本机密钥无法读取");
            var secrets = await _secrets.GetAsync(ct: ct).ConfigureAwait(false);
            resolved = secrets.GatewayKeys;
        }

        var usable = resolved
            .Where(k => k != null && !string.IsNullOrEmpty(k.Key) && !k.Key.Contains('\r') && !k.Key.Contains('\n'))
            .Select(k => new SecretGatewayKey { Id = k.Id ?? "", Name = string.IsNullOrEmpty(k.Name) ? "网关" : k.Name, Key = k.Key })
            .ToList();
        var secretValues = usable.Select(k => k.Key).ToList();

        if (usable.Count == 0)
        {
            return SecretScrubber.Scrub(new GatewayBalanceSnapshot
            {
                Ok = true,
                Items = new List<GatewayBalanceItem>(),
                AsOf = _now().UtcDateTime.ToString("o"),
                Cached = false,
                Code = "no_keys",
            }, secretValues);
        }

        var key = Fingerprint(usable);
        var now = _now();
        var ttl = ttlMs ?? CacheTtlMs();
        Task<GatewayBalanceSnapshot>? wait = null;
        lock (_gate)
        {
            if (!force && _cache != null && _cache.Key == key && (now - _cache.At).TotalMilliseconds < (_cache.TtlMs ?? ttl))
            {
                var hit = ApplyNames(Clone(_cache.Value), usable);
                hit.Cached = true;
                return SecretScrubber.Scrub(hit, secretValues);
            }
            if (!force && _inflight != null && _inflightKey == key && !_inflight.IsCompleted)
                wait = _inflight;
            else
            {
                _inflight = LoadAndCacheAsync(usable, secretValues, key, origin, ttl, ct);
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

    async Task<GatewayBalanceSnapshot> LoadAndCacheAsync(
        List<SecretGatewayKey> keys, List<string> secretValues, string key, string? origin, int ttl, CancellationToken ct)
    {
        var value = await LoadFreshAsync(keys, origin, ct).ConfigureAwait(false);
        var allFailed = value.Items.Count > 0 && value.Items.All(i => !i.Ok);
        lock (_gate)
        {
            if (allFailed && _lastGood != null && _lastGood.Key == key)
            {
                var stale = ApplyNames(Clone(_lastGood.Value), keys);
                stale.Cached = true;
                stale.Stale = true;
                stale = SecretScrubber.Scrub(stale, secretValues);
                _cache = new CacheEntry { Key = key, At = _now(), Value = stale, TtlMs = ErrorTtlMs };
                return stale;
            }
            var clean = SecretScrubber.Scrub(value, secretValues);
            _cache = new CacheEntry { Key = key, At = _now(), Value = clean, TtlMs = allFailed ? ErrorTtlMs : ttl };
            if (!allFailed) _lastGood = new LastGood { Key = key, Value = clean };
            var fresh = Clone(clean);
            fresh.Cached = false;
            return SecretScrubber.Scrub(fresh, secretValues);
        }
    }

    async Task<GatewayBalanceSnapshot> LoadFreshAsync(List<SecretGatewayKey> keys, string? origin, CancellationToken ct)
    {
        var ctxOrigin = (origin ?? GatewayOrigin()).TrimEnd('/');
        var items = await Task.WhenAll(keys.Select(k => FetchKeyInfoAsync(k, ctxOrigin, ct))).ConfigureAwait(false);
        return new GatewayBalanceSnapshot
        {
            Ok = true,
            Items = items.ToList(),
            AsOf = _now().UtcDateTime.ToString("o"),
            Cached = false,
        };
    }

    async Task<GatewayBalanceItem> FetchKeyInfoAsync(SecretGatewayKey entry, string origin, CancellationToken ct)
    {
        var url = origin + "/key/info";
        HttpResponseMessage? res = null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                res = await RequestOnceAsync(url, HttpMethod.Get, entry, ct).ConfigureAwait(false);
                if (res.StatusCode == HttpStatusCode.MethodNotAllowed)
                {
                    res.Dispose();
                    res = await RequestOnceAsync(url, HttpMethod.Post, entry, ct).ConfigureAwait(false);
                }
                if ((int)res.StatusCode >= 500 && attempt == 0)
                {
                    res.Dispose();
                    res = null;
                    await Task.Delay(200, ct).ConfigureAwait(false);
                    continue;
                }
                break;
            }
            catch
            {
                res?.Dispose();
                res = null;
                if (attempt == 1) return Fail(entry, "网关暂时不可用", "upstream_error");
                await Task.Delay(200, ct).ConfigureAwait(false);
            }
        }

        if (res is null) return Fail(entry, "网关暂时不可用", "upstream_error");
        using (res)
        {
            if ((int)res.StatusCode is >= 300 and < 400) return Fail(entry, "网关密钥无效", "invalid_key");
            string text;
            try { text = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false); }
            catch { return Fail(entry, "网关余额不可用", "upstream_error"); }
            JsonElement? json = null;
            if (!string.IsNullOrEmpty(text))
            {
                try { json = JsonDocument.Parse(text).RootElement.Clone(); }
                catch { json = null; }
            }
            if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return Fail(entry, "网关密钥无效", "invalid_key");
            if (!res.IsSuccessStatusCode || json is null || json.Value.ValueKind != JsonValueKind.Object)
                return Fail(entry, "网关余额不可用", "upstream_error");
            var parsed = ParseKeyInfo(json.Value);
            return new GatewayBalanceItem
            {
                Id = entry.Id,
                Name = entry.Name,
                Ok = true,
                Remaining = parsed.Remaining,
                Limit = parsed.Limit,
                Used = parsed.Used,
                Percent = parsed.Percent,
            };
        }
    }

    async Task<HttpResponseMessage> RequestOnceAsync(string url, HttpMethod method, SecretGatewayKey entry, CancellationToken ct)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.TryAddWithoutValidation("Accept", "application/json");
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + entry.Key);
        req.Headers.TryAddWithoutValidation("x-api-key", entry.Key);
        req.Headers.TryAddWithoutValidation("User-Agent", "workflow-board/1.0");
        if (method == HttpMethod.Post)
            req.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        return await _http.SendAsync(req, cts.Token).ConfigureAwait(false);
    }

    public static (double? Used, double? Limit, double? Remaining, double? Percent) ParseKeyInfo(JsonElement payload)
    {
        var root = payload.ValueKind == JsonValueKind.Object ? payload : default;
        var info = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("info", out var i) && i.ValueKind == JsonValueKind.Object
            ? i : root;
        var usedRaw = FirstNumber(info, "spend", "used", "total_spend", "totalSpend");
        var limitRaw = FirstNumber(info, "max_budget", "maxBudget", "limit");
        var remainingRaw = FirstNumber(info, "remaining", "remaining_budget", "remain_budget");
        var used = usedRaw is null ? (double?)null : RoundMoney(usedRaw.Value);
        var limit = limitRaw is null ? (double?)null : RoundMoney(limitRaw.Value);
        var remaining = remainingRaw is null ? (double?)null : RoundMoney(remainingRaw.Value);
        if (limit != null && used != null && remaining is null) remaining = RoundMoney(limit.Value - used.Value);
        if (limit != null && remaining != null && used is null) used = RoundMoney(limit.Value - remaining.Value);
        if (limit is null && used != null && remaining != null) limit = RoundMoney(used.Value + remaining.Value);
        if (remaining != null && remaining < 0) remaining = 0;
        var percent = used != null && limit != null ? CursorSpendClient.UsedPercent(used, limit) : null;
        return (used, limit, remaining, percent);
    }

    static GatewayBalanceItem Fail(SecretGatewayKey entry, string error, string code) => new()
    {
        Id = entry.Id,
        Name = entry.Name,
        Ok = false,
        Error = error,
        Code = code,
    };

    static GatewayBalanceSnapshot ApplyNames(GatewayBalanceSnapshot snapshot, List<SecretGatewayKey> keys)
    {
        var byId = keys.ToDictionary(k => k.Id, k => k.Name);
        snapshot.Items = snapshot.Items.Select(item =>
        {
            if (byId.TryGetValue(item.Id, out var name)) item.Name = name;
            return item;
        }).ToList();
        return snapshot;
    }

    static string Fingerprint(List<SecretGatewayKey> keys)
    {
        var raw = string.Join('\n', keys.Select(k => $"{k.Id}\0{k.Key}"));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
    }

    static double RoundMoney(double n) => Math.Round(n * 100) / 100;

    static int CacheTtlMs()
    {
        var raw = Environment.GetEnvironmentVariable("GATEWAY_CACHE_TTL_MS");
        if (string.IsNullOrEmpty(raw)) return DefaultTtlMs;
        return int.TryParse(raw, out var n) && n >= 0 ? n : DefaultTtlMs;
    }

    public static string GatewayOrigin() =>
        (Environment.GetEnvironmentVariable("SHOKZAI_ORIGIN")
         ?? Environment.GetEnvironmentVariable("GATEWAY_ORIGIN")
         ?? DefaultOrigin).TrimEnd('/');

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

    static GatewayBalanceSnapshot Clone(GatewayBalanceSnapshot s) => new()
    {
        Ok = s.Ok,
        AsOf = s.AsOf,
        Cached = s.Cached,
        Stale = s.Stale,
        Code = s.Code,
        Error = s.Error,
        Items = s.Items.Select(i => new GatewayBalanceItem
        {
            Id = i.Id,
            Name = i.Name,
            Ok = i.Ok,
            Remaining = i.Remaining,
            Limit = i.Limit,
            Used = i.Used,
            Percent = i.Percent,
            Error = i.Error,
            Code = i.Code,
        }).ToList(),
    };

    sealed class CacheEntry
    {
        public string Key { get; set; } = "";
        public DateTimeOffset At { get; set; }
        public GatewayBalanceSnapshot Value { get; set; } = new();
        public int? TtlMs { get; set; }
    }

    sealed class LastGood
    {
        public string Key { get; set; } = "";
        public GatewayBalanceSnapshot Value { get; set; } = new();
    }
}
