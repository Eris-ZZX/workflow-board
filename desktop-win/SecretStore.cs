using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace WorkflowBoard;

/// <summary>
/// 本机密钥文件：%LocalAppData%\WorkflowBoard\secrets.json。
/// 包装与 Node <c>server/secrets.js</c> 一致：<c>{ v, alg:"dpapi", blob }</c>。
/// blob 是 CryptProtectData / CurrentUser、无额外熵（与 PowerShell ProtectedData 互通）。
/// </summary>
internal static class SecretStore
{
    private const uint CryptProtectUiForbidden = 0x1;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static string FilePath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WorkflowBoard",
            "secrets.json");

    internal static bool Exists => File.Exists(FilePath);

    internal static SecretPayload Read()
    {
        string text;
        try
        {
            text = File.ReadAllText(FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SecretStoreException("本机密钥无法读取");
        }

        SecretWrapper? wrapper;
        try
        {
            wrapper = JsonSerializer.Deserialize<SecretWrapper>(text, Json);
        }
        catch (JsonException)
        {
            throw new SecretStoreException("本机密钥无法读取");
        }
        if (wrapper is null || !string.Equals(wrapper.Alg, "dpapi", StringComparison.Ordinal) || string.IsNullOrEmpty(wrapper.Blob))
            throw new SecretStoreException("本机密钥无法读取");

        byte[] protectedBytes;
        try
        {
            protectedBytes = Convert.FromBase64String(wrapper.Blob);
        }
        catch (FormatException)
        {
            throw new SecretStoreException("本机密钥无法读取");
        }

        var plain = Unprotect(protectedBytes);
        try
        {
            var payload = JsonSerializer.Deserialize<SecretPayload>(plain, Json);
            return payload ?? new SecretPayload();
        }
        catch (JsonException)
        {
            throw new SecretStoreException("本机密钥无法读取");
        }
        finally
        {
            Array.Clear(plain, 0, plain.Length);
        }
    }

    internal static void Save(SecretPayload payload)
    {
        var inner = JsonSerializer.SerializeToUtf8Bytes(new SecretPayload
        {
            CursorSessionToken = payload.CursorSessionToken ?? "",
            GatewayKeys = payload.GatewayKeys ?? new List<SecretGatewayKey>(),
        }, Json);
        byte[] protectedBytes;
        try
        {
            protectedBytes = Protect(inner);
        }
        finally
        {
            Array.Clear(inner, 0, inner.Length);
        }

        var wrapper = JsonSerializer.Serialize(new SecretWrapper
        {
            V = 1,
            Alg = "dpapi",
            Blob = Convert.ToBase64String(protectedBytes),
        }, Json);
        var path = FilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, wrapper);
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>文件还不存在时，从仓根 .env 读一次（不写盘）。没有就返回空。</summary>
    internal static SecretPayload ReadEnv(string? repoRoot)
    {
        var payload = new SecretPayload();
        if (string.IsNullOrEmpty(repoRoot)) return payload;
        var envPath = Path.Combine(repoRoot, ".env");
        if (!File.Exists(envPath)) return payload;
        Dictionary<string, string> map;
        try
        {
            map = ReadEnvFile(envPath);
        }
        catch (IOException)
        {
            return payload;
        }
        if (map.TryGetValue("CURSOR_SESSION_TOKEN", out var token))
            payload.CursorSessionToken = token.Trim();
        var raw = map.TryGetValue("SHOKZAI_KEYS", out var shok) ? shok
            : map.TryGetValue("GATEWAY_KEYS", out var alt) ? alt : "";
        payload.GatewayKeys = ParseGatewayList(raw);
        return payload;
    }

    internal static List<SecretGatewayKey> ParseGatewayList(string? raw)
    {
        var list = new List<SecretGatewayKey>();
        if (string.IsNullOrWhiteSpace(raw)) return list;
        foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            var name = part[..eq].Trim();
            var key = part[(eq + 1)..].Trim();
            if (name.Length == 0 || key.Length == 0 || key.Contains('\r') || key.Contains('\n')) continue;
            list.Add(new SecretGatewayKey
            {
                Id = Guid.NewGuid().ToString("n"),
                Name = name,
                Key = key,
            });
        }
        return list;
    }

    private static Dictionary<string, string> ReadEnvFile(string path)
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

    private static byte[] Protect(byte[] plain)
    {
        var inBlob = default(DataBlob);
        var outBlob = default(DataBlob);
        inBlob.CbData = plain.Length;
        inBlob.PbData = Marshal.AllocHGlobal(plain.Length);
        try
        {
            Marshal.Copy(plain, 0, inBlob.PbData, plain.Length);
            if (!CryptProtectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, ref outBlob))
                throw new SecretStoreException("本机密钥无法写入");
            var result = new byte[outBlob.CbData];
            Marshal.Copy(outBlob.PbData, result, 0, outBlob.CbData);
            return result;
        }
        finally
        {
            if (inBlob.PbData != IntPtr.Zero) Marshal.FreeHGlobal(inBlob.PbData);
            if (outBlob.PbData != IntPtr.Zero) LocalFree(outBlob.PbData);
        }
    }

    private static byte[] Unprotect(byte[] protectedBytes)
    {
        var inBlob = default(DataBlob);
        var outBlob = default(DataBlob);
        inBlob.CbData = protectedBytes.Length;
        inBlob.PbData = Marshal.AllocHGlobal(protectedBytes.Length);
        try
        {
            Marshal.Copy(protectedBytes, 0, inBlob.PbData, protectedBytes.Length);
            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, ref outBlob))
                throw new SecretStoreException("本机密钥无法读取");
            var result = new byte[outBlob.CbData];
            Marshal.Copy(outBlob.PbData, result, 0, outBlob.CbData);
            return result;
        }
        finally
        {
            if (inBlob.PbData != IntPtr.Zero) Marshal.FreeHGlobal(inBlob.PbData);
            if (outBlob.PbData != IntPtr.Zero) LocalFree(outBlob.PbData);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int CbData;
        public IntPtr PbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DataBlob dataIn,
        IntPtr description,
        IntPtr entropy,
        IntPtr reserved,
        IntPtr prompt,
        uint flags,
        ref DataBlob dataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DataBlob dataIn,
        IntPtr description,
        IntPtr entropy,
        IntPtr reserved,
        IntPtr prompt,
        uint flags,
        ref DataBlob dataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr handle);
}

internal sealed class SecretStoreException : Exception
{
    internal SecretStoreException(string message) : base(message) { }
}

/// <summary>DPAPI 明文 JSON。字段名与 Node 一致（camelCase）。</summary>
public sealed class SecretPayload
{
    public string CursorSessionToken { get; set; } = "";
    public List<SecretGatewayKey> GatewayKeys { get; set; } = new();
}

public sealed class SecretGatewayKey
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Key { get; set; } = "";
}

internal sealed class SecretWrapper
{
    public int V { get; set; } = 1;
    public string Alg { get; set; } = "dpapi";
    public string Blob { get; set; } = "";
}
