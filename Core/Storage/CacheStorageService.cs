using System.Globalization;
using WorkflowBoard.Core.Services;

namespace WorkflowBoard.Core.Storage;

/// <summary>
/// Disk usage helpers for service logs and WebView2 cache folders.
/// Missing, locked, or unreadable files are skipped; callers never see exceptions.
/// </summary>
public static class CacheStorageService
{
    public static readonly string[] WebViewCacheFolderNames =
    {
        "Cache",
        "Code Cache",
        "GPUCache",
        "DawnCache",
        "DawnGraphiteCache",
        "DawnWebGPUCache",
        "GrShaderCache",
        "ShaderCache",
        "GraphiteDawnCache",
        "CacheStorage",
    };

    public static string FormatSize(long bytes)
    {
        if (bytes <= 0) return "0 B";
        if (bytes < 1024) return bytes.ToString(CultureInfo.InvariantCulture) + " B";
        if (bytes < 1024L * 1024)
            return (bytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " KB";
        if (bytes < 1024L * 1024 * 1024)
            return (bytes / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
        return (bytes / (1024.0 * 1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture) + " GB";
    }

    public static DirectoryMeasure MeasureDirectory(string dir)
    {
        var measure = new DirectoryMeasure();
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return measure;
        WalkFiles(dir, measure);
        return measure;
    }

    public static LogMeasure MeasureServiceLogs(string logsDir) => LogRetention.MeasureLogs(logsDir);

    public static WebViewStorageMeasure MeasureWebView(string webViewRoot)
    {
        var result = new WebViewStorageMeasure
        {
            Total = MeasureDirectory(webViewRoot),
        };
        foreach (var cacheDir in FindWebViewCacheDirectories(webViewRoot))
        {
            var part = MeasureDirectory(cacheDir);
            result.Cache.FileCount += part.FileCount;
            result.Cache.TotalBytes += part.TotalBytes;
        }
        return result;
    }

    public static DirectoryClearResult ClearWebViewDiskCache(string webViewRoot)
    {
        var result = new DirectoryClearResult();
        foreach (var cacheDir in FindWebViewCacheDirectories(webViewRoot))
            ClearDirectoryContents(cacheDir, result);
        return result;
    }

    public static DirectoryClearResult ClearWebViewProfileData(string webViewRoot)
    {
        var result = new DirectoryClearResult();
        if (string.IsNullOrEmpty(webViewRoot) || !Directory.Exists(webViewRoot)) return result;
        ClearDirectoryContents(webViewRoot, result);
        return result;
    }

    public static List<string> FindWebViewCacheDirectories(string webViewRoot)
    {
        var found = new List<string>();
        if (string.IsNullOrEmpty(webViewRoot) || !Directory.Exists(webViewRoot)) return found;
        CollectCacheDirectories(webViewRoot, found);
        return found;
    }

    static void CollectCacheDirectories(string dir, List<string> found)
    {
        string[] children;
        try { children = Directory.GetDirectories(dir); }
        catch { return; }

        foreach (var child in children)
        {
            var name = Path.GetFileName(child) ?? "";
            if (IsCacheFolderName(name))
            {
                found.Add(child);
                continue;
            }
            CollectCacheDirectories(child, found);
        }
    }

    static bool IsCacheFolderName(string name)
    {
        foreach (var known in WebViewCacheFolderNames)
        {
            if (string.Equals(name, known, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    static void WalkFiles(string dir, DirectoryMeasure measure)
    {
        string[] files;
        try { files = Directory.GetFiles(dir); }
        catch { files = Array.Empty<string>(); }

        foreach (var file in files)
        {
            try
            {
                var info = new FileInfo(file);
                if (!info.Exists) continue;
                measure.FileCount++;
                measure.TotalBytes += info.Length;
            }
            catch
            {
                // Ignore locked or racing files.
            }
        }

        string[] children;
        try { children = Directory.GetDirectories(dir); }
        catch { return; }

        foreach (var child in children)
            WalkFiles(child, measure);
    }

    static void ClearDirectoryContents(string dir, DirectoryClearResult result)
    {
        if (!Directory.Exists(dir)) return;

        string[] files;
        try { files = Directory.GetFiles(dir); }
        catch
        {
            result.LockedCount++;
            return;
        }

        foreach (var file in files)
        {
            long size = 0;
            try { size = new FileInfo(file).Length; } catch { /* ignore */ }
            try
            {
                File.Delete(file);
                result.DeletedCount++;
                result.FreedBytes += size;
            }
            catch
            {
                result.LockedCount++;
            }
        }

        string[] children;
        try { children = Directory.GetDirectories(dir); }
        catch { return; }

        foreach (var child in children)
        {
            ClearDirectoryContents(child, result);
            try
            {
                if (Directory.Exists(child) && Directory.GetFileSystemEntries(child).Length == 0)
                    Directory.Delete(child);
            }
            catch
            {
                // Leave locked leftovers in place.
            }
        }
    }
}

public sealed class DirectoryMeasure
{
    public int FileCount { get; set; }
    public long TotalBytes { get; set; }
}

public sealed class WebViewStorageMeasure
{
    public DirectoryMeasure Cache { get; set; } = new();
    public DirectoryMeasure Total { get; set; } = new();
}

public sealed class DirectoryClearResult
{
    public int DeletedCount { get; set; }
    public int LockedCount { get; set; }
    public long FreedBytes { get; set; }
}
