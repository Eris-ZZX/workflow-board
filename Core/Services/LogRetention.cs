namespace WorkflowBoard.Core.Services;

/// <summary>
/// Per-service log budget: 5 MB active file + at most one 5 MB backup (<c>.log.1</c>).
/// Rotation and cleanup never throw and never stop a running service.
/// </summary>
public static class LogRetention
{
    public const long MaxTotalBytesPerService = 10 * 1024 * 1024;
    public const long ActiveLogLimitBytes = 5 * 1024 * 1024;

    public static void RotateIfNeeded(string logFile)
    {
        try
        {
            if (string.IsNullOrEmpty(logFile) || !File.Exists(logFile)) return;
            var info = new FileInfo(logFile);
            if (!info.Exists || info.Length < ActiveLogLimitBytes) return;

            var backup = logFile + ".1";
            if (!TryWriteTail(logFile, backup, ActiveLogLimitBytes)) return;
            if (!TryDeleteOrTruncate(logFile))
            {
                // Backup is in place; leaving a locked active log is safer than failing startup.
            }
        }
        catch
        {
            // Locked or unreadable logs must not block service start.
        }
    }

    public static LogMeasure MeasureLogs(string logsDir)
    {
        var measure = new LogMeasure();
        foreach (var file in EnumerateLogFiles(logsDir))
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
                // Skip files that disappear or cannot be stated.
            }
        }
        return measure;
    }

    public static LogClearResult ClearLogs(string logsDir)
    {
        var result = new LogClearResult();
        var backups = new List<string>();
        var actives = new List<string>();
        foreach (var file in EnumerateLogFiles(logsDir))
        {
            if (file.EndsWith(".log.1", StringComparison.OrdinalIgnoreCase)) backups.Add(file);
            else actives.Add(file);
        }

        foreach (var file in backups)
            ClearOne(file, result);
        foreach (var file in actives)
            ClearOne(file, result);
        return result;
    }

    public static bool IsRetainedLogFile(string path)
    {
        var name = Path.GetFileName(path) ?? "";
        if (name.EndsWith(".log.1", StringComparison.OrdinalIgnoreCase)) return true;
        return name.EndsWith(".log", StringComparison.OrdinalIgnoreCase);
    }

    static IEnumerable<string> EnumerateLogFiles(string logsDir)
    {
        if (string.IsNullOrEmpty(logsDir) || !Directory.Exists(logsDir))
            yield break;

        string[] files;
        try { files = Directory.GetFiles(logsDir); }
        catch { yield break; }

        foreach (var file in files)
        {
            if (IsRetainedLogFile(file))
                yield return file;
        }
    }

    static void ClearOne(string path, LogClearResult result)
    {
        long size = 0;
        try { size = new FileInfo(path).Length; } catch { /* ignore */ }

        try
        {
            File.Delete(path);
            result.DeletedCount++;
            result.FreedBytes += size;
            return;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            // Fall through to truncate for logs still held by a running service.
        }
        catch
        {
            result.LockedCount++;
            return;
        }

        if (TryTruncate(path))
        {
            result.TruncatedCount++;
            result.FreedBytes += size;
            return;
        }

        result.LockedCount++;
    }

    static bool TryWriteTail(string source, string dest, long maxBytes)
    {
        var tmp = dest + ".tmp";
        try
        {
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var length = input.Length;
                var take = length > maxBytes ? maxBytes : length;
                if (take < length)
                    input.Seek(length - take, SeekOrigin.Begin);

                using (var output = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    CopyBytes(input, output, take);
                }
            }

            Compat.MoveOverwrite(tmp, dest);
            return true;
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* ignore */ }
            return false;
        }
    }

    static void CopyBytes(Stream input, Stream output, long count)
    {
        var buffer = new byte[81920];
        var remaining = count;
        while (remaining > 0)
        {
            var toRead = remaining > buffer.Length ? buffer.Length : (int)remaining;
            var read = input.Read(buffer, 0, toRead);
            if (read <= 0) break;
            output.Write(buffer, 0, read);
            remaining -= read;
        }
    }

    static bool TryDeleteOrTruncate(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            return TryTruncate(path);
        }
        catch
        {
            return false;
        }
    }

    static bool TryTruncate(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            fs.SetLength(0);
            return true;
        }
        catch
        {
            return false;
        }
    }
}

public sealed class LogMeasure
{
    public int FileCount { get; set; }
    public long TotalBytes { get; set; }
}

public sealed class LogClearResult
{
    public int DeletedCount { get; set; }
    public int TruncatedCount { get; set; }
    public int LockedCount { get; set; }
    public long FreedBytes { get; set; }
}
