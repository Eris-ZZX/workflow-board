using System.Net;
using System.Text.Json;
using WorkflowBoard.Core.Secrets;
using WorkflowBoard.Core.Spend;

namespace WorkflowBoard.Core.Tests;

public class SpendAndSecretsTests
{
    const string Token = "unit-only-token-do-not-leak";
    const string KeyA = "sk-secret-alpha-key";

    [Fact]
    public async Task Cursor_spend_falls_back_on_transient_failure_and_marks_stale()
    {
        var down = false;
        var handler = new StubHandler(req =>
        {
            if (down) return StubHandler.Json(500, "{\"error\":\"boom\"}");
            return SpendOk(req);
        });
        using var http = new HttpClient(handler) ;
        var client = new CursorSpendClient(http);
        client.ClearCache();

        var first = await client.GetAsync(Token, ttlMs: 0, origin: "http://dashboard.test");
        Assert.True(first.Ok);
        Assert.Equal("Bot $34 · Cursor $73 · 限 $601", first.Text);
        Assert.DoesNotContain(Token, JsonSerializer.Serialize(first));

        down = true;
        var fallback = await client.GetAsync(Token, ttlMs: 0, origin: "http://dashboard.test");
        Assert.True(fallback.Ok);
        Assert.True(fallback.Stale);
        Assert.Equal(first.Text, fallback.Text);

        var cached = await client.GetAsync(Token, ttlMs: 600_000, origin: "http://dashboard.test");
        Assert.True(cached.Cached);
        Assert.True(cached.Stale);
    }

    [Fact]
    public async Task Cursor_spend_session_expired_does_not_fall_back()
    {
        var unauthorized = false;
        var handler = new StubHandler(req =>
        {
            if (unauthorized) return StubHandler.Json(401, "{\"error\":\"not_authenticated\"}");
            return SpendOk(req);
        });
        using var http = new HttpClient(handler);
        var client = new CursorSpendClient(http);
        client.ClearCache();
        await client.GetAsync(Token, ttlMs: 0, origin: "http://dashboard.test");
        unauthorized = true;
        var ex = await Assert.ThrowsAsync<CursorSpendException>(() => client.GetAsync(Token, ttlMs: 0, origin: "http://dashboard.test"));
        Assert.Equal("session_expired", ex.Code);
        Assert.DoesNotContain(Token, ex.Message);
    }

    [Fact]
    public async Task Gateway_all_keys_fail_falls_back_to_last_good()
    {
        var down = false;
        var handler = new StubHandler(req =>
        {
            Assert.DoesNotContain(KeyA, req.RequestUri!.ToString());
            if (down) return StubHandler.Json(500, "{\"error\":\"boom\"}");
            return StubHandler.Json(200, "{\"info\":{\"spend\":20,\"max_budget\":100}}");
        });
        using var http = new HttpClient(handler);
        var client = new GatewayBalanceClient(http);
        client.ClearCache();
        var keys = new[] { new SecretGatewayKey { Id = "a", Name = "主号", Key = KeyA } };
        var first = await client.GetAsync(keys, ttlMs: 0, origin: "http://gateway.test");
        Assert.True(first.Items[0].Ok);
        Assert.Equal(80, first.Items[0].Remaining);
        Assert.DoesNotContain(KeyA, JsonSerializer.Serialize(first));

        down = true;
        var fallback = await client.GetAsync(keys, ttlMs: 0, origin: "http://gateway.test");
        Assert.True(fallback.Stale);
        Assert.True(fallback.Items[0].Ok);
        Assert.Equal(80, fallback.Items[0].Remaining);

        var cached = await client.GetAsync(keys, ttlMs: 600_000, origin: "http://gateway.test");
        Assert.True(cached.Cached);
    }

    [Fact]
    public void ParseKeyInfo_computes_remaining_and_percent()
    {
        using var doc = JsonDocument.Parse("{\"key\":\"" + KeyA + "\",\"info\":{\"spend\":20.004,\"max_budget\":100}}");
        var parsed = GatewayBalanceClient.ParseKeyInfo(doc.RootElement);
        Assert.Equal(20, parsed.Used);
        Assert.Equal(100, parsed.Limit);
        Assert.Equal(80, parsed.Remaining);
        Assert.Equal(20, parsed.Percent);
    }

    [Fact]
    public async Task Secrets_env_fallback_file_mtime_invalidation_and_no_plaintext_leak()
    {
        var dir = TestSupport.TempDir();
        try
        {
            var file = Path.Combine(dir, "secrets.json");
            var envFile = Path.Combine(dir, ".env");
            File.WriteAllText(envFile, "CURSOR_SESSION_TOKEN=env-secret-token\nSHOKZAI_KEYS=主号=sk-env-secret\n");

            var store = new SecretStore(
                new IdentitySecretProtector(),
                () => file,
                () => true,
                () => new Dictionary<string, string>(),
                envFile);

            var fromEnv = await store.GetAsync();
            Assert.Equal("env-secret-token", fromEnv.CursorSessionToken);
            Assert.Equal("env", fromEnv.Source);

            await store.WriteAsync(new SecretPayload
            {
                CursorSessionToken = "file-secret-token",
                GatewayKeys = [new SecretGatewayKey { Id = "g", Name = "主号", Key = "sk-file-secret" }],
            });

            var disk = File.ReadAllText(file);
            Assert.DoesNotContain("file-secret-token", disk);
            Assert.DoesNotContain("sk-file-secret", disk);

            var first = await store.GetAsync(force: true);
            Assert.Equal("file-secret-token", first.CursorSessionToken);
            Assert.Equal("file", first.Source);

            await Task.Delay(20);
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(2));
            await store.WriteAsync(new SecretPayload
            {
                CursorSessionToken = "rotated-secret-token",
                GatewayKeys = [new SecretGatewayKey { Id = "g", Name = "主号", Key = "sk-rotated" }],
            });
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(4));

            var rotated = await store.GetAsync();
            Assert.Equal("rotated-secret-token", rotated.CursorSessionToken);
            Assert.Equal("sk-rotated", rotated.GatewayKeys[0].Key);

            var meta = SecretStore.PublicMeta(rotated);
            var metaJson = JsonSerializer.Serialize(meta);
            Assert.DoesNotContain("rotated-secret-token", metaJson);
            Assert.DoesNotContain("sk-rotated", metaJson);
            Assert.True(meta.CursorSessionSet);
            Assert.Equal(1, meta.GatewayKeyCount);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Secrets_mtime_change_does_not_reuse_old_cache_when_decrypt_fails()
    {
        var dir = TestSupport.TempDir();
        try
        {
            var file = Path.Combine(dir, "secrets.json");
            var protector = new FlakyProtector(new IdentitySecretProtector());
            var store = new SecretStore(protector, () => file, () => true, () => new Dictionary<string, string>());
            await store.WriteAsync(new SecretPayload { CursorSessionToken = "old-secret-token" });
            var first = await store.GetAsync(force: true);
            Assert.Equal("old-secret-token", first.CursorSessionToken);

            await store.WriteAsync(new SecretPayload { CursorSessionToken = "new-secret-token" });
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(3));
            protector.FailuresRemaining = 10;
            var ex = await Assert.ThrowsAsync<SecretStoreException>(() => store.GetAsync(force: true));
            Assert.DoesNotContain("old-secret-token", ex.Message);
            Assert.DoesNotContain("new-secret-token", ex.Message);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Secrets_transient_decrypt_failure_reuses_last_good_when_mtime_unchanged()
    {
        var dir = TestSupport.TempDir();
        try
        {
            var file = Path.Combine(dir, "flaky.json");
            var protector = new FlakyProtector(new IdentitySecretProtector());
            var store = new SecretStore(protector, () => file, () => true, () => new Dictionary<string, string>());
            await store.WriteAsync(new SecretPayload
            {
                CursorSessionToken = "flaky-token",
                GatewayKeys = [new SecretGatewayKey { Id = "g", Name = "主号", Key = "sk-flaky" }],
            });
            var first = await store.GetAsync(force: true);
            Assert.Equal("flaky-token", first.CursorSessionToken);

            protector.FailuresRemaining = 10;
            var fallback = await store.GetAsync(force: true);
            Assert.Equal("flaky-token", fallback.CursorSessionToken);
            Assert.True(fallback.Stale);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Secrets_retries_and_coalesces_concurrent_unprotect()
    {
        var dir = TestSupport.TempDir();
        try
        {
            var file = Path.Combine(dir, "secrets.json");
            var protector = new FlakyProtector(new IdentitySecretProtector(), failures: 1) { Delay = TimeSpan.FromMilliseconds(80) };
            var store = new SecretStore(protector, () => file, () => true, () => new Dictionary<string, string>());
            await store.WriteAsync(new SecretPayload { CursorSessionToken = "concurrent-token" });
            store.ClearCache();
            protector.UnprotectCalls = 0;
            protector.FailuresRemaining = 1;

            var tasks = Enumerable.Range(0, 5).Select(_ => store.GetAsync()).ToArray();
            var results = await Task.WhenAll(tasks);
            Assert.All(results, r => Assert.Equal("concurrent-token", r.CursorSessionToken));
            Assert.True(protector.UnprotectCalls <= 3, $"expected coalesced retries, got {protector.UnprotectCalls}");
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Plain_wrapper_is_rejected_by_default()
    {
        var dir = TestSupport.TempDir();
        try
        {
            var file = Path.Combine(dir, "plain.json");
            var blob = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("{\"cursorSessionToken\":\"sess-PLAIN\",\"gatewayKeys\":[]}"));
            File.WriteAllText(file, "{\"v\":1,\"alg\":\"plain\",\"blob\":\"" + blob + "\"}");
            var store = new SecretStore(new IdentitySecretProtector(), () => file, () => false, () => new Dictionary<string, string>());
            var ex = await Assert.ThrowsAsync<SecretStoreException>(() => store.GetAsync(force: true));
            Assert.Equal("plain_rejected", ex.Code);
            Assert.DoesNotContain("sess-PLAIN", ex.Message);
        }
        finally { Directory.Delete(dir, true); }
    }

    static HttpResponseMessage SpendOk(HttpRequestMessage req)
    {
        var path = req.RequestUri!.AbsolutePath;
        if (path.Contains("get-current-period-usage"))
        {
            return StubHandler.Json(200, """
                {"billingCycleStart":"2026-10-02T00:00:00.000Z","billingCycleEnd":"2026-11-02T00:00:00.000Z","spendLimitUsage":{"individualLimit":60100},"echoedForTest":"unit-only-token-do-not-leak"}
                """);
        }
        if (path.Contains("get-current-billing-cycle"))
        {
            var start = DateTimeOffset.Parse("2026-11-01T00:00:00Z").ToUnixTimeMilliseconds();
            var end = DateTimeOffset.Parse("2026-12-01T00:00:00Z").ToUnixTimeMilliseconds();
            return StubHandler.Json(200, $"{{\"startDateEpochMillis\":{start},\"endDateEpochMillis\":{end}}}");
        }
        if (path.Contains("get-hard-limit"))
            return StubHandler.Json(200, "{\"hardLimit\":601}");
        if (path.Contains("get-daily-spend-by-category"))
        {
            return StubHandler.Json(200, """
                {"effectiveLimitCents":60100,"dailySpend":[
                  {"day":"2026-11-02","category":"Grok Bot","spendCents":2000},
                  {"day":"2026-11-03","category":"Grok Bot","spendCents":1400},
                  {"day":"2026-11-02","category":"Cursor","spendCents":5000},
                  {"day":"2026-11-03","category":"Cloud Agents","spendCents":2300}
                ]}
                """);
        }
        return StubHandler.Json(404, "{}");
    }
}
