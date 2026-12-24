using System.Text.Json;

namespace WorkflowBoard.Core.Secrets;

public static class SecretScrubber
{
    public static T Scrub<T>(T value, IEnumerable<string?> secrets)
    {
        var list = secrets.Where(s => !string.IsNullOrEmpty(s) && s!.Length >= 4).Select(s => s!).Distinct().ToList();
        if (list.Count == 0) return value;
        string text;
        try { text = JsonSerializer.Serialize(value); }
        catch { return value; }

        var hit = false;
        foreach (var secret in list)
        {
            var encoded = Uri.EscapeDataString(secret);
            if (text.Contains(secret, StringComparison.Ordinal) || (encoded != secret && text.Contains(encoded, StringComparison.Ordinal)))
            {
                text = text.Replace(secret, "[redacted]", StringComparison.Ordinal)
                    .Replace(encoded, "[redacted]", StringComparison.Ordinal);
                hit = true;
            }
        }
        if (!hit) return value;
        try { return JsonSerializer.Deserialize<T>(text)!; }
        catch { return value; }
    }

    public static string ScrubText(string? text, IEnumerable<string?> secrets)
    {
        var s = text ?? "";
        foreach (var secret in secrets.Where(x => !string.IsNullOrEmpty(x) && x!.Length >= 4).Select(x => x!))
        {
            s = s.Replace(secret, "[redacted]", StringComparison.Ordinal);
            var encoded = Uri.EscapeDataString(secret);
            if (encoded != secret) s = s.Replace(encoded, "[redacted]", StringComparison.Ordinal);
        }
        return s;
    }

    public static bool ContainsSecret(string? text, IEnumerable<string?> secrets)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (var secret in secrets.Where(x => !string.IsNullOrEmpty(x) && x!.Length >= 4).Select(x => x!))
        {
            if (text.Contains(secret, StringComparison.Ordinal)) return true;
            var encoded = Uri.EscapeDataString(secret);
            if (encoded != secret && text.Contains(encoded, StringComparison.Ordinal)) return true;
        }
        return false;
    }
}
