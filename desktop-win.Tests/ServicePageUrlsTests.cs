using WorkflowBoard;

namespace WorkflowBoard.Desktop.Tests;

public class ServicePageUrlsTests
{
    [Fact]
    public void UserDataFolder_lives_under_local_app_data()
    {
        var root = Path.Combine(Path.GetTempPath(), "wb-local-app");
        var folder = ServiceWebViewPaths.UserDataFolder(root);
        Assert.Equal(Path.Combine(root, "WorkflowBoard", "WebView2"), folder);
        Assert.DoesNotContain("services.json", folder, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UserDataFolder_default_uses_local_application_data()
    {
        var expected = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WorkflowBoard",
            "WebView2");
        Assert.Equal(expected, ServiceWebViewPaths.UserDataFolder());
    }

    [Theory]
    [InlineData("sample-web", "Sample Web App", "apps", 3005, true)]
    [InlineData("pqe-platform", "pqe-platform", "apps", 3088, true)]
    [InlineData("pg17", "PostgreSQL 17", "infra", 5432, false)]
    [InlineData("redis", "Redis", "infra", 6379, false)]
    [InlineData("no-port", "No Port", "apps", 0, false)]
    public void HasBrowsablePage_skips_database_and_portless_services(
        string key, string name, string group, int port, bool expected)
    {
        Assert.Equal(expected, ServicePageUrls.HasBrowsablePage(key, name, group, port));
    }

    [Fact]
    public void InitialUrl_and_reset_url_use_loopback_http()
    {
        var initial = ServicePageUrls.InitialUrl("pqe-platform", "pqe-platform", "apps", 3088);
        Assert.Equal("http://localhost:3088", initial);
        Assert.Equal(initial, ServicePageUrls.ResetUrl(initial));
        Assert.Null(ServicePageUrls.InitialUrl("pg17", "PostgreSQL 17", "infra", 5432));
        Assert.Null(ServicePageUrls.ResetUrl(" "));
    }

    [Theory]
    [InlineData("http://localhost:3088/app", true)]
    [InlineData("http://127.0.0.1:3088/", true)]
    [InlineData("https://127.0.0.1/", true)]
    [InlineData("http://[::1]:3088/", true)]
    [InlineData("https://example.com/", false)]
    [InlineData("mailto:dev@example.com", false)]
    public void IsLocalOrLoopback_detects_local_hosts(string url, bool expected)
    {
        Assert.Equal(expected, ServicePageUrls.IsLocalOrLoopback(url));
    }

    [Fact]
    public void SameOrigin_treats_localhost_and_loopback_as_equivalent_hosts()
    {
        Assert.True(ServicePageUrls.IsSameOrigin("http://localhost:3088/docs", "http://127.0.0.1:3088"));
        Assert.False(ServicePageUrls.IsSameOrigin("http://127.0.0.1:3005/", "http://127.0.0.1:3088"));
    }

    [Theory]
    [InlineData("http://127.0.0.1:3088/next", true)]
    [InlineData("https://example.com/docs", true)]
    [InlineData("mailto:dev@example.com", false)]
    [InlineData("", false)]
    public void Popup_http_links_stay_in_the_current_webview(string url, bool expected)
    {
        Assert.Equal(expected, ServicePageUrls.ShouldNavigateInPlace(
            url, "http://127.0.0.1:3088/", "http://127.0.0.1:3088"));
    }

    [Fact]
    public void BindService_refresh_keeps_navigated_url_for_the_same_service()
    {
        var kept = ServicePageUrls.CurrentUrlAfterBind(
            "pqe-platform",
            "http://localhost:3088/problems",
            "pqe-platform",
            "http://localhost:3088");
        Assert.Equal("http://localhost:3088/problems", kept);

        var switched = ServicePageUrls.CurrentUrlAfterBind(
            "pqe-platform",
            "http://localhost:3088/problems",
            "other-web",
            "http://localhost:5173");
        Assert.Equal("http://localhost:5173", switched);
    }
}
