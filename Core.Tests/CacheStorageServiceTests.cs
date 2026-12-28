using WorkflowBoard.Core.Services;
using WorkflowBoard.Core.Storage;

namespace WorkflowBoard.Core.Tests;

public class CacheStorageServiceTests
{
    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(-8, "0 B")]
    [InlineData(512, "512 B")]
    [InlineData(12698, "12.4 KB")]
    [InlineData(76336333, "72.8 MB")]
    public void FormatSize_uses_human_units(long bytes, string expected)
    {
        Assert.Equal(expected, CacheStorageService.FormatSize(bytes));
    }

    [Fact]
    public void MeasureDirectory_sums_nested_files_and_skips_missing_roots()
    {
        Assert.Equal(0, CacheStorageService.MeasureDirectory("").TotalBytes);
        Assert.Equal(0, CacheStorageService.MeasureDirectory(Path.Combine(Path.GetTempPath(), "wb-missing-" + Guid.NewGuid().ToString("n"))).FileCount);

        var dir = TestSupport.TempDir();
        try
        {
            var nested = Path.Combine(dir, "a", "b");
            Directory.CreateDirectory(nested);
            File.WriteAllBytes(Path.Combine(dir, "one.bin"), new byte[10]);
            File.WriteAllBytes(Path.Combine(nested, "two.bin"), new byte[25]);

            var measure = CacheStorageService.MeasureDirectory(dir);
            Assert.Equal(2, measure.FileCount);
            Assert.Equal(35, measure.TotalBytes);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void MeasureServiceLogs_matches_retention_measure()
    {
        var dir = TestSupport.TempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "svc.log"), "abcd");
            File.WriteAllText(Path.Combine(dir, "svc.log.1"), "ef");
            File.WriteAllText(Path.Combine(dir, "_run_svc.bat"), "ignored");

            var measure = CacheStorageService.MeasureServiceLogs(dir);
            Assert.Equal(2, measure.FileCount);
            Assert.Equal(6, measure.TotalBytes);
            Assert.Equal(LogRetention.MeasureLogs(dir).TotalBytes, measure.TotalBytes);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void MeasureWebView_counts_cache_folders_separately_from_profile_total()
    {
        var root = TestSupport.TempDir();
        try
        {
            var cache = Path.Combine(root, "EBWebView", "Default", "Cache");
            var code = Path.Combine(root, "EBWebView", "Default", "Code Cache");
            var gpu = Path.Combine(root, "EBWebView", "Default", "GPUCache");
            var cookies = Path.Combine(root, "EBWebView", "Default");
            Directory.CreateDirectory(cache);
            Directory.CreateDirectory(code);
            Directory.CreateDirectory(gpu);
            File.WriteAllBytes(Path.Combine(cache, "data_0"), new byte[100]);
            File.WriteAllBytes(Path.Combine(code, "js"), new byte[40]);
            File.WriteAllBytes(Path.Combine(gpu, "gpu"), new byte[10]);
            File.WriteAllBytes(Path.Combine(cookies, "Cookies"), new byte[7]);

            var measure = CacheStorageService.MeasureWebView(root);
            Assert.Equal(150, measure.Cache.TotalBytes);
            Assert.Equal(3, measure.Cache.FileCount);
            Assert.Equal(157, measure.Total.TotalBytes);
            Assert.Equal(4, measure.Total.FileCount);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void ClearWebViewDiskCache_removes_cache_folders_and_keeps_cookies()
    {
        var root = TestSupport.TempDir();
        try
        {
            var cache = Path.Combine(root, "EBWebView", "Default", "Cache");
            var cookies = Path.Combine(root, "EBWebView", "Default", "Cookies");
            Directory.CreateDirectory(cache);
            File.WriteAllBytes(Path.Combine(cache, "data_0"), new byte[32]);
            File.WriteAllText(cookies, "session");

            var result = CacheStorageService.ClearWebViewDiskCache(root);
            Assert.True(result.DeletedCount >= 1);
            Assert.False(File.Exists(Path.Combine(cache, "data_0")));
            Assert.True(File.Exists(cookies));
            Assert.Equal("session", File.ReadAllText(cookies));
        }
        finally { Directory.Delete(root, true); }
    }
}
