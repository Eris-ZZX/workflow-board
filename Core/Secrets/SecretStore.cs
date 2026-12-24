using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WorkflowBoard.Core.Secrets;

/// <summary>
/// Local secrets: DPAPI file at %LocalAppData%\WorkflowBoard\secrets.json, with .env / environment fallback.
/// Cache is keyed by path + mtime; a changed mtime always invalidates the previous plaintext cache.
/// Decrypt retries and coalesces concurrent readers. Plaintext never appears in exception messages.
/// </summary>
public sealed class SecretStore
{
    const string AlgDpapi = "dpapi";
    const string AlgPlain = "plain";
    const int MaxBlobChars = 256 * 1024;
    const int UnprotectAttempts = 3;

    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    readonly ISecretProtector _protector;
    readonly Func<string> _path;
    readonly Func<bool> _allowPlain;
    readonly Func<IReadOnlyDictionary<string, string>> _env;
    readonly string? _envFile;
    readonly object _gate = new();

    CacheEntry? _memory;
    Inflight? _inflight;
    readonly Dictionary<string, Task<byte[]>> _unprotectInflight = new(StringComparer.Ordinal);

    public SecretStore(
        ISecretProtector? protector = null,
        Func<string>? path = null,
        Func<bool>? allowPlain = null,
        Func<IReadOnlyDictionary<string, string>>? env = null,
        string? envFile = null)
    {
        _protector = protector ?? new DpapiSecretProtector();
        _path = path ?? DefaultSecretsPath;
        _allowPlain = allowPlain ?? (() => Environment.GetEnvironmentVariable("WORKFLOW_BOARD_SECRETS_ALLOW_PLAIN") == "1");
        _env = env ?? ReadProcessEnv;
        _envFile = envFile;
    }

    public static string DefaultSecretsPath()
    {
        var overridePath = Environment.GetEnvironmentVariable("WORKFLOW_BOARD_SECRETS_PATH");
        if (!string.IsNullOrEmpty(overridePath)) return overridePath;
        var baseDir = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (string.IsNullOrEmpty(baseDir))
        {
            baseDir = OperatingSystem.IsWindows()
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "Local")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        }
        return Path.Combine(baseDir, "WorkflowBoard", "secrets.json");
    }

    public void ClearCache()
    {
        lock (_gate)
        {
            _memory = null;
            _inflight = null;
        }
    }

    public static SecretPublicMeta PublicMeta(SecretPayload secrets) => new()
    {
        CursorSessionSet = !string.IsNullOrEmpty(secrets.CursorSessionToken),
        GatewayKeyCount = secrets.GatewayKeys.Count,
    };

    public async Task<SecretPayload> GetAsync(bool force = false, CancellationToken ct = default)
    {
        var file = _path();
        FileInfo? info = null;
        try
        {
            var fi = new FileInfo(file);
            if (fi.Exists) info = fi;
        }
        catch
        {
            info = null;
        }

        if (info is null)
            return ReadEnvSecrets();

        var mtime = info.LastWriteTimeUtc.Ticks;
        Task<SecretPayload>? wait = null;
        lock (_gate)
        {
            // File mtime change always drops the previous plaintext cache, including last-good fallback.
            if (_memory != null && (_memory.Path != file || _memory.MtimeTicks != mtime))
                _memory = null;

            if (!force && _memory != null && _memory.Path == file && _memory.MtimeTicks == mtime)
                return Clone(_memory.Value);

            if (!force && _inflight != null && _inflight.Path == file && _inflight.MtimeTicks == mtime && !_inflight.Task.IsCompleted)
                wait = _inflight.Task;
            else
            {
                var task = ReadFileAsync(file, mtime, ct);
                _inflight = new Inflight { Path = file, MtimeTicks = mtime, Task = task };
                wait = task;
            }
        }
        try
        {
            return Clone(await wait!.ConfigureAwait(false));
        }
        finally
        {
            lock (_gate)
            {
                if (_inflight?.Task == wait) _inflight = null;
            }
        }
    }

    public async Task WriteAsync(SecretPayload secrets, string? alg = null, CancellationToken ct = default)
    {
        var file = _path();
        var normalized = Normalize(secrets, "file");
        var inner = JsonSerializer.SerializeToUtf8Bytes(new
        {
            cursorSessionToken = normalized.CursorSessionToken,
            gatewayKeys = normalized.GatewayKeys,
        }, Json);

        var usePlain = alg == AlgPlain && _allowPlain();
        byte[] protectedBytes;
        try
        {
            protectedBytes = usePlain ? inner.ToArray() : await ProtectWithRetryAsync(inner, ct).ConfigureAwait(false);
        }
        catch (SecretStoreException)
        {
            throw;
        }
        catch
        {
            throw new SecretStoreException("本机密钥无法写入");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(inner);
        }

        string wrapper;
        try
        {
            wrapper = JsonSerializer.Serialize(new { v = 1, alg = usePlain ? AlgPlain : AlgDpapi, blob = Convert.ToBase64String(protectedBytes) }, Json);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(protectedBytes);
        }
        var dir = Path.GetDirectoryName(file);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = file + ".tmp";
        await File.WriteAllTextAsync(tmp, wrapper, ct).ConfigureAwait(false);
        File.Move(tmp, file, overwrite: true);
        ClearCache();
    }

    async Task<SecretPayload> ReadFileAsync(string file, long mtime, CancellationToken ct)
    {
        try
        {
            var value = await ReadSecretsFileAsync(file, ct).ConfigureAwait(false);
            lock (_gate) _memory = new CacheEntry { Path = file, MtimeTicks = mtime, Value = value };
            return value;
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                // Transient decrypt failure may reuse last-good only when the file has not changed.
                if (_memory != null && _memory.Path == file && _memory.MtimeTicks == mtime)
                {
                    var stale = Clone(_memory.Value);
                    stale.Stale = true;
                    return stale;
                }
            }
            if (ex is SecretStoreException sse) throw sse;
            throw new SecretStoreException("本机密钥无法读取");
        }
    }

    async Task<SecretPayload> ReadSecretsFileAsync(string file, CancellationToken ct)
    {
        string text;
        try { text = await File.ReadAllTextAsync(file, ct).ConfigureAwait(false); }
        catch { throw new SecretStoreException("本机密钥无法读取"); }
        if (text.Length > MaxBlobChars) throw new SecretStoreException("本机密钥无法读取");

        JsonDocument doc;
        try { doc = JsonDocument.Parse(text); }
        catch { throw new SecretStoreException("本机密钥无法读取"); }

        using (doc)
        {
            var root = doc.RootElement;
            var alg = root.TryGetProperty("alg", out var algEl) ? algEl.GetString() : null;
            var blobText = root.TryGetProperty("blob", out var blobEl) && blobEl.ValueKind == JsonValueKind.String
                ? blobEl.GetString() ?? ""
                : "";
            if (string.IsNullOrEmpty(blobText) || blobText.Length > MaxBlobChars)
                throw new SecretStoreException("本机密钥无法读取");

            byte[] plain;
            if (alg == AlgDpapi)
            {
                byte[] protectedBytes;
                try { protectedBytes = Convert.FromBase64String(blobText); }
                catch { throw new SecretStoreException("本机密钥无法读取"); }
                plain = await UnprotectWithRetryAsync(protectedBytes, ct).ConfigureAwait(false);
            }
            else if (alg == AlgPlain && _allowPlain())
            {
                try { plain = Convert.FromBase64String(blobText); }
                catch { throw new SecretStoreException("本机密钥无法读取"); }
            }
            else
            {
                throw new SecretStoreException("本机密钥无法读取", alg == AlgPlain ? "plain_rejected" : "secrets_unreadable");
            }

            try
            {
                var json = JsonSerializer.Deserialize<StoredPayload>(plain, Json) ?? new StoredPayload();
                return Normalize(new SecretPayload
                {
                    CursorSessionToken = json.CursorSessionToken ?? json.CursorSessionTokenSnake ?? "",
                    GatewayKeys = json.GatewayKeys ?? json.GatewayKeysSnake ?? new List<SecretGatewayKey>(),
                }, "file");
            }
            catch (SecretStoreException) { throw; }
            catch { throw new SecretStoreException("本机密钥无法读取"); }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
    }

    async Task<byte[]> UnprotectWithRetryAsync(byte[] protectedBytes, CancellationToken ct)
    {
        var cacheKey = Convert.ToHexString(SHA256.HashData(protectedBytes));
        Task<byte[]> task;
        lock (_gate)
        {
            if (_unprotectInflight.TryGetValue(cacheKey, out var existing))
                task = existing;
            else
            {
                task = UnprotectRetryLoop(protectedBytes, ct);
                _unprotectInflight[cacheKey] = task;
            }
        }
        try { return await task.ConfigureAwait(false); }
        finally
        {
            lock (_gate)
            {
                if (_unprotectInflight.TryGetValue(cacheKey, out var current) && current == task)
                    _unprotectInflight.Remove(cacheKey);
            }
        }
    }

    async Task<byte[]> UnprotectRetryLoop(byte[] protectedBytes, CancellationToken ct)
    {
        Exception? last = null;
        for (var i = 0; i < UnprotectAttempts; i++)
        {
            try { return await _protector.UnprotectAsync(protectedBytes, ct).ConfigureAwait(false); }
            catch (Exception ex)
            {
                last = ex;
                if (i < UnprotectAttempts - 1)
                    await Task.Delay(150 * (i + 1), ct).ConfigureAwait(false);
            }
        }
        throw last ?? new SecretStoreException("本机密钥无法读取");
    }

    async Task<byte[]> ProtectWithRetryAsync(byte[] plain, CancellationToken ct)
    {
        Exception? last = null;
        for (var i = 0; i < UnprotectAttempts; i++)
        {
            try { return await _protector.ProtectAsync(plain, ct).ConfigureAwait(false); }
            catch (Exception ex)
            {
                last = ex;
                if (i < UnprotectAttempts - 1)
                    await Task.Delay(150 * (i + 1), ct).ConfigureAwait(false);
            }
        }
        throw last ?? new SecretStoreException("本机密钥无法写入");
    }

    SecretPayload ReadEnvSecrets()
    {
        var env = MergeEnv();
        env.TryGetValue("CURSOR_SESSION_TOKEN", out var token);
        env.TryGetValue("SHOKZAI_KEYS", out var keys);
        if (string.IsNullOrEmpty(keys)) env.TryGetValue("GATEWAY_KEYS", out keys);
        return new SecretPayload
        {
            CursorSessionToken = (token ?? "").Trim(),
            GatewayKeys = ParseGatewayEnv(keys),
            Source = "env",
        };
    }

    public static List<SecretGatewayKey> ParseGatewayEnv(string? raw)
    {
        var text = (raw ?? "").Trim();
        var keys = new List<SecretGatewayKey>();
        if (text.Length == 0) return keys;
        foreach (var part in text.Split(','))
        {
            var piece = part.Trim();
            if (piece.Length == 0) continue;
            var eq = piece.IndexOf('=');
            if (eq <= 0) continue;
            var name = piece[..eq].Trim();
            var key = piece[(eq + 1)..].Trim();
            if (name.Length == 0 || key.Length == 0 || key.Contains('\r') || key.Contains('\n')) continue;
            keys.Add(new SecretGatewayKey { Id = StableId(name, key), Name = name, Key = key });
        }
        return keys;
    }

    public static string StableId(string name, string key)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{name}\0{key}"));
        return "k" + Convert.ToHexString(hash).ToLowerInvariant()[..12];
    }

    static SecretPayload Normalize(SecretPayload obj, string source)
    {
        var token = (obj.CursorSessionToken ?? "").Trim();
        var keys = new List<SecretGatewayKey>();
        foreach (var item in obj.GatewayKeys ?? new List<SecretGatewayKey>())
        {
            var key = (item.Key ?? "").Trim();
            var name = (item.Name ?? "").Trim();
            if (key.Length == 0 || key.Contains('\r') || key.Contains('\n')) continue;
            var id = string.IsNullOrWhiteSpace(item.Id) ? StableId(string.IsNullOrEmpty(name) ? "网关" : name, key) : item.Id.Trim();
            keys.Add(new SecretGatewayKey { Id = id, Name = string.IsNullOrEmpty(name) ? "网关" : name, Key = key });
        }
        return new SecretPayload { CursorSessionToken = token, GatewayKeys = keys, Source = source, Stale = obj.Stale };
    }

    static SecretPayload Clone(SecretPayload src) => new()
    {
        CursorSessionToken = src.CursorSessionToken,
        GatewayKeys = src.GatewayKeys.Select(k => new SecretGatewayKey { Id = k.Id, Name = k.Name, Key = k.Key }).ToList(),
        Source = src.Source,
        Stale = src.Stale,
    };

    Dictionary<string, string> MergeEnv()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!string.IsNullOrEmpty(_envFile) && File.Exists(_envFile))
        {
            foreach (var kv in ReadEnvFile(_envFile))
                map[kv.Key] = kv.Value;
        }
        foreach (var kv in _env())
            map[kv.Key] = kv.Value;
        return map;
    }

    public static Dictionary<string, string> ReadEnvFile(string path)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (line.StartsWith("export ", StringComparison.Ordinal)) line = line[7..].Trim();
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
                value = value[1..^1];
            map[key] = value;
        }
        return map;
    }

    static IReadOnlyDictionary<string, string> ReadProcessEnv()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in new[] { "CURSOR_SESSION_TOKEN", "SHOKZAI_KEYS", "GATEWAY_KEYS" })
        {
            var v = Environment.GetEnvironmentVariable(key);
            if (v != null) map[key] = v;
        }
        return map;
    }

    sealed class CacheEntry
    {
        public string Path { get; set; } = "";
        public long MtimeTicks { get; set; }
        public SecretPayload Value { get; set; } = new();
    }

    sealed class Inflight
    {
        public string Path { get; set; } = "";
        public long MtimeTicks { get; set; }
        public Task<SecretPayload> Task { get; set; } = null!;
    }

    sealed class StoredPayload
    {
        public string? CursorSessionToken { get; set; }
        public string? CursorSessionTokenSnake { get; set; }
        public List<SecretGatewayKey>? GatewayKeys { get; set; }
        public List<SecretGatewayKey>? GatewayKeysSnake { get; set; }
    }
}
