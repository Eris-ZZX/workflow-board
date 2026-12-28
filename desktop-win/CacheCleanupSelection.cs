namespace WorkflowBoard;

/// <summary>
/// WPF-free selection math for the disk-cache preview dialog.
/// </summary>
public static class CacheCleanupSelection
{
    public static bool CanConfirm(bool logsSelected, bool webViewSelected) =>
        logsSelected || webViewSelected;

    public static long EstimateBytes(
        bool logsSelected,
        bool webViewSelected,
        bool cookiesSelected,
        long logBytes,
        long webCacheBytes,
        long webTotalBytes)
    {
        long total = 0;
        if (logsSelected) total += logBytes < 0 ? 0 : logBytes;
        if (!webViewSelected) return total;

        total += webCacheBytes < 0 ? 0 : webCacheBytes;
        if (cookiesSelected)
        {
            var extra = webTotalBytes - webCacheBytes;
            if (extra > 0) total += extra;
        }
        return total;
    }
}
