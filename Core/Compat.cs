using System.Net.Http;
using System.Security.Cryptography;
using System.Text;

namespace WorkflowBoard.Core;

/// <summary>
/// net48 stand-ins for APIs that exist on net10. String/collection extensions live in the
/// global namespace so existing call sites keep compiling on both TFMs.
/// </summary>
public static class Compat
{
    public static bool IsWindows()
    {
#if NETFRAMEWORK
        return Environment.OSVersion.Platform == PlatformID.Win32NT;
#else
        return OperatingSystem.IsWindows();
#endif
    }

    public static int ProcessId
    {
        get
        {
#if NETFRAMEWORK
            return System.Diagnostics.Process.GetCurrentProcess().Id;
#else
            return Environment.ProcessId;
#endif
        }
    }

    public static string? ProcessPath
    {
        get
        {
#if NETFRAMEWORK
            try { return System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName; }
            catch { return null; }
#else
            return Environment.ProcessPath;
#endif
        }
    }

    public static byte[] HashData(byte[] data)
    {
#if NETFRAMEWORK
        using var sha = SHA256.Create();
        return sha.ComputeHash(data);
#else
        return SHA256.HashData(data);
#endif
    }

    public static string ToHexString(byte[] data)
    {
#if NETFRAMEWORK
        var sb = new StringBuilder(data.Length * 2);
        foreach (var b in data) sb.Append(b.ToString("X2"));
        return sb.ToString();
#else
        return Convert.ToHexString(data);
#endif
    }

    public static void ZeroMemory(byte[] data)
    {
        if (data is null || data.Length == 0) return;
#if NETFRAMEWORK
        Array.Clear(data, 0, data.Length);
#else
        CryptographicOperations.ZeroMemory(data);
#endif
    }

    public static void MoveOverwrite(string source, string dest)
    {
#if NETFRAMEWORK
        if (File.Exists(dest)) File.Delete(dest);
        File.Move(source, dest);
#else
        File.Move(source, dest, overwrite: true);
#endif
    }

    public static Task<string> ReadAllTextAsync(string path, CancellationToken ct = default)
    {
#if NETFRAMEWORK
        ct.ThrowIfCancellationRequested();
        return Task.Run(() => File.ReadAllText(path), ct);
#else
        return File.ReadAllTextAsync(path, ct);
#endif
    }

    public static Task WriteAllTextAsync(string path, string contents, CancellationToken ct = default)
    {
#if NETFRAMEWORK
        ct.ThrowIfCancellationRequested();
        return Task.Run(() => File.WriteAllText(path, contents), ct);
#else
        return File.WriteAllTextAsync(path, contents, ct);
#endif
    }
}

/// <summary>
/// net48 extensions. On net10 the BCL instance methods take precedence, so behavior stays the same.
/// </summary>
public static class CompatExtensions
{
    public static bool Contains(this string? value, string other, StringComparison comparison) =>
        value != null && value.IndexOf(other, comparison) >= 0;

    public static bool Contains(this string value, char other) =>
        value.IndexOf(other) >= 0;

    public static bool StartsWith(this string value, char other) =>
        value.Length > 0 && value[0] == other;

    public static bool EndsWith(this string value, char other) =>
        value.Length > 0 && value[value.Length - 1] == other;

    public static string[] Split(this string value, char separator, StringSplitOptions options) =>
        value.Split(new[] { separator }, options);

    public static string[] Split(this string value, char separator, int count) =>
        value.Split(new[] { separator }, count);

    public static string Replace(this string value, string oldValue, string? newValue, StringComparison comparison)
    {
        if (string.IsNullOrEmpty(oldValue)) throw new ArgumentException("oldValue cannot be empty.", nameof(oldValue));
        if (value.Length == 0) return value;
        var sb = new StringBuilder();
        var start = 0;
        while (start < value.Length)
        {
            var idx = value.IndexOf(oldValue, start, comparison);
            if (idx < 0)
            {
                sb.Append(value, start, value.Length - start);
                break;
            }
            sb.Append(value, start, idx - start);
            sb.Append(newValue);
            start = idx + oldValue.Length;
        }
        return sb.ToString();
    }

    public static HashSet<T> ToHashSet<T>(this IEnumerable<T> source) =>
        new HashSet<T>(source);

    public static HashSet<T> ToHashSet<T>(this IEnumerable<T> source, IEqualityComparer<T>? comparer) =>
        new HashSet<T>(source, comparer);

    public static bool TryAdd<TKey, TValue>(this Dictionary<TKey, TValue> dictionary, TKey key, TValue value)
        where TKey : notnull
    {
        if (dictionary.ContainsKey(key)) return false;
        dictionary.Add(key, value);
        return true;
    }

    public static Task<string> ReadAsStringAsync(this HttpContent content, CancellationToken ct)
    {
#if NETFRAMEWORK
        ct.ThrowIfCancellationRequested();
        return content.ReadAsStringAsync();
#else
        return content.ReadAsStringAsync(ct);
#endif
    }

    public static Task<Stream> ReadAsStreamAsync(this HttpContent content, CancellationToken ct)
    {
#if NETFRAMEWORK
        ct.ThrowIfCancellationRequested();
        return content.ReadAsStreamAsync();
#else
        return content.ReadAsStreamAsync(ct);
#endif
    }
}
