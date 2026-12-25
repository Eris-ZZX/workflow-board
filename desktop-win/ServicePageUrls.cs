using System.Net;

namespace WorkflowBoard;

/// <summary>Builds service entry URLs and classifies in-app vs external navigation.</summary>
public static class ServicePageUrls
{
    static readonly HashSet<int> NonHttpPorts =
    [
        1433, 1521, 3306, 3307, 5432, 5433, 5672, 6379, 11211, 27017,
    ];

    static readonly string[] NonHttpHints =
    [
        "postgres", "postgresql", "mysql", "mariadb", "redis", "mongo",
        "sqlserver", "mssql", "memcached", "rabbitmq",
    ];

    public static bool HasBrowsablePage(string? key, string? name, string? group, int port)
    {
        if (port <= 0 || port > 65535) return false;
        if (NonHttpPorts.Contains(port)) return false;
        return !LooksLikeNonHttpService(key) && !LooksLikeNonHttpService(name) && !LooksLikeNonHttpService(group);
    }

    public static string? InitialUrl(string? key, string? name, string? group, int port) =>
        HasBrowsablePage(key, name, group, port) ? "http://localhost:" + port : null;

    /// <summary>
    /// Periodic BindService refreshes must keep the in-page URL when the same
    /// service is already open; only a service switch resets to the entry URL.
    /// </summary>
    public static string CurrentUrlAfterBind(
        string? previousServiceId,
        string? previousCurrentUrl,
        string serviceId,
        string initialUrl)
    {
        if (!string.IsNullOrWhiteSpace(previousServiceId)
            && string.Equals(previousServiceId, serviceId, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(previousCurrentUrl))
            return previousCurrentUrl!;
        return initialUrl;
    }

    public static string? ResetUrl(string? initialUrl) =>
        string.IsNullOrWhiteSpace(initialUrl) ? null : initialUrl!.Trim();

    public static bool IsHttpUrl(string? url) =>
        TryCreateUri(url, out var uri) && IsHttpScheme(uri);

    public static bool IsLocalOrLoopback(string? url)
    {
        if (!TryCreateUri(url, out var uri) || !IsHttpScheme(uri)) return false;
        return IsLoopbackHost(uri.Host);
    }

    public static bool IsSameOrigin(string? url, string? originUrl)
    {
        if (!TryCreateUri(url, out var uri) || !TryCreateUri(originUrl, out var origin))
            return false;
        if (!IsHttpScheme(uri) || !IsHttpScheme(origin)) return false;
        return string.Equals(uri.Scheme, origin.Scheme, StringComparison.OrdinalIgnoreCase)
            && HostEquals(uri.Host, origin.Host)
            && uri.Port == origin.Port;
    }

    /// <summary>
    /// Popup / target=_blank navigations stay inside the current WebView2 for
    /// local, same-origin, and ordinary http(s) page links.
    /// </summary>
    public static bool ShouldNavigateInPlace(string? targetUrl, string? currentUrl, string? initialUrl)
    {
        if (!IsHttpUrl(targetUrl)) return false;
        if (IsLocalOrLoopback(targetUrl)) return true;
        if (IsSameOrigin(targetUrl, currentUrl) || IsSameOrigin(targetUrl, initialUrl)) return true;
        return true;
    }

    public static bool TryCreateUri(string? url, out Uri uri)
    {
        uri = null!;
        if (string.IsNullOrWhiteSpace(url)) return false;
        return Uri.TryCreate(url!.Trim(), UriKind.Absolute, out uri!);
    }

    static bool IsHttpScheme(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps;

    static bool IsLoopbackHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;
        if (host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)) return true;
        if (host.Equals("::1", StringComparison.OrdinalIgnoreCase)) return true;
        if (IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip)) return true;
        return false;
    }

    static bool HostEquals(string left, string right)
    {
        if (string.Equals(left, right, StringComparison.OrdinalIgnoreCase)) return true;
        return IsLoopbackHost(left) && IsLoopbackHost(right);
    }

    static bool LooksLikeNonHttpService(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        foreach (var hint in NonHttpHints)
        {
            if (value.Contains(hint, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
