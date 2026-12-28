using WorkflowBoard.Core.Services;

namespace WorkflowBoard.Core.Tests;

public class LogRetentionTests
{
    [Fact]
    public void RotateIfNeeded_leaves_logs_under_5mb_untouched()
    {
        var dir = TestSupport.TempDir();
        try
        {
            var log = Path.Combine(dir, "svc.log");
            WriteRepeated(log, (int)LogRetention.ActiveLogLimitBytes - 1, (byte)'a');
            LogRetention.RotateIfNeeded(log);
            Assert.Equal(LogRetention.ActiveLogLimitBytes - 1, new FileInfo(log).Length);
            Assert.False(File.Exists(log + ".1"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void RotateIfNeeded_moves_5mb_log_to_backup_and_clears_active_file()
    {
        var dir = TestSupport.TempDir();
        try
        {
            var log = Path.Combine(dir, "svc.log");
            WriteRepeated(log, (int)LogRetention.ActiveLogLimitBytes, (byte)'b');
            LogRetention.RotateIfNeeded(log);

            Assert.True(File.Exists(log + ".1"));
            Assert.Equal(LogRetention.ActiveLogLimitBytes, new FileInfo(log + ".1").Length);
            Assert.True(!File.Exists(log) || new FileInfo(log).Length == 0);
            Assert.False(File.Exists(log + ".2"));
            Assert.True(TotalLogBytes(dir) <= LogRetention.MaxTotalBytesPerService);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void RotateIfNeeded_truncates_legacy_12mb_log_to_last_5mb_backup()
    {
        var dir = TestSupport.TempDir();
        try
        {
            var log = Path.Combine(dir, "pqe-platform.log");
            var head = 7 * 1024 * 1024;
            var tail = (int)LogRetention.ActiveLogLimitBytes;
            WriteHeadTail(log, head, (byte)'H', tail, (byte)'T');

            LogRetention.RotateIfNeeded(log);

            var backup = log + ".1";
            Assert.True(File.Exists(backup));
            Assert.Equal(LogRetention.ActiveLogLimitBytes, new FileInfo(backup).Length);
            Assert.All(File.ReadAllBytes(backup), b => Assert.Equal((byte)'T', b));
            Assert.True(!File.Exists(log) || new FileInfo(log).Length == 0);
            Assert.True(TotalLogBytes(dir) <= LogRetention.MaxTotalBytesPerService);
            Assert.False(File.Exists(log + ".2"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void RotateIfNeeded_overwrites_previous_backup_without_creating_log2()
    {
        var dir = TestSupport.TempDir();
        try
        {
            var log = Path.Combine(dir, "svc.log");
            WriteRepeated(log, (int)LogRetention.ActiveLogLimitBytes, (byte)'1');
            LogRetention.RotateIfNeeded(log);
            WriteRepeated(log, (int)LogRetention.ActiveLogLimitBytes, (byte)'2');
            LogRetention.RotateIfNeeded(log);

            Assert.True(File.Exists(log + ".1"));
            Assert.All(File.ReadAllBytes(log + ".1"), b => Assert.Equal((byte)'2', b));
            Assert.False(File.Exists(log + ".2"));
            Assert.True(!File.Exists(log) || new FileInfo(log).Length == 0);
            Assert.True(TotalLogBytes(dir) <= LogRetention.MaxTotalBytesPerService);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void RotateIfNeeded_never_throws_when_log_directory_is_locked()
    {
        if (!CanLockWithUnixMode()) return;

        var dir = TestSupport.TempDir();
        var log = Path.Combine(dir, "svc.log");
        try
        {
            WriteRepeated(log, (int)LogRetention.ActiveLogLimitBytes, (byte)'x');
            LockDirectory(dir);
            var ex = Record.Exception(() => LogRetention.RotateIfNeeded(log));
            Assert.Null(ex);
            Assert.True(File.Exists(log));
        }
        finally
        {
            UnlockDirectory(dir);
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void MeasureLogs_counts_log_and_backup_and_ignores_sidecar_files()
    {
        var dir = TestSupport.TempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "svc.log"), "hello");
            File.WriteAllText(Path.Combine(dir, "svc.log.1"), "world!");
            File.WriteAllText(Path.Combine(dir, "_run_svc.bat"), "echo");
            File.WriteAllText(Path.Combine(dir, ".starting.json"), "{}");
            File.WriteAllText(Path.Combine(dir, ".gitkeep"), "");

            var measure = LogRetention.MeasureLogs(dir);
            Assert.Equal(2, measure.FileCount);
            Assert.Equal(11, measure.TotalBytes);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ClearLogs_deletes_logs_and_keeps_sidecar_files()
    {
        var dir = TestSupport.TempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "svc.log"), "hello");
            File.WriteAllText(Path.Combine(dir, "svc.log.1"), "old");
            File.WriteAllText(Path.Combine(dir, "_run_svc.bat"), "echo");
            File.WriteAllText(Path.Combine(dir, ".starting.json"), "{}");
            File.WriteAllText(Path.Combine(dir, ".gitkeep"), "");

            var result = LogRetention.ClearLogs(dir);
            Assert.Equal(0, result.LockedCount);
            Assert.False(File.Exists(Path.Combine(dir, "svc.log")));
            Assert.False(File.Exists(Path.Combine(dir, "svc.log.1")));
            Assert.True(File.Exists(Path.Combine(dir, "_run_svc.bat")));
            Assert.True(File.Exists(Path.Combine(dir, ".starting.json")));
            Assert.True(File.Exists(Path.Combine(dir, ".gitkeep")));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ClearLogs_skips_locked_files_without_throwing()
    {
        if (!CanLockWithUnixMode()) return;

        var dir = TestSupport.TempDir();
        var log = Path.Combine(dir, "svc.log");
        try
        {
            File.WriteAllText(log, "held-by-service");
            File.WriteAllText(Path.Combine(dir, "svc.log.1"), "backup");
            LockDirectory(dir);

            LogClearResult? result = null;
            var ex = Record.Exception(() => result = LogRetention.ClearLogs(dir));
            Assert.Null(ex);
            Assert.NotNull(result);
            Assert.True(result!.LockedCount >= 1);
            Assert.True(File.Exists(log));
        }
        finally
        {
            UnlockDirectory(dir);
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void DefaultProcessLauncher_Start_rotates_oversized_log_before_launch()
    {
        var dir = TestSupport.TempDir();
        try
        {
            var logs = Path.Combine(dir, "logs");
            Directory.CreateDirectory(logs);
            var log = Path.Combine(logs, "demo.log");
            WriteRepeated(log, (int)LogRetention.ActiveLogLimitBytes, (byte)'z');

            var launcher = new DefaultProcessLauncher(new MapPortTable());
            launcher.Start(new ServiceDef { Key = "demo", Cmd = "true", Dir = dir, Port = 1 }, dir);

            Assert.True(File.Exists(log + ".1"));
            Assert.Equal(LogRetention.ActiveLogLimitBytes, new FileInfo(log + ".1").Length);
            Assert.True(TotalLogBytes(logs) <= LogRetention.MaxTotalBytesPerService + 4096);
        }
        finally { TryDeleteTempDir(dir); }
    }

    static void TryDeleteTempDir(string dir)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            try
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, true);
                return;
            }
            catch (IOException)
            {
                Thread.Sleep(40 * (attempt + 1));
            }
            catch (UnauthorizedAccessException)
            {
                Thread.Sleep(40 * (attempt + 1));
            }
        }
    }

    static bool CanLockWithUnixMode() => !OperatingSystem.IsWindows();

    static void LockDirectory(string dir)
    {
        if (OperatingSystem.IsWindows()) return;
        foreach (var file in Directory.GetFiles(dir))
            File.SetUnixFileMode(file, UnixFileMode.UserRead);
        File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
    }

    static void UnlockDirectory(string dir)
    {
        if (OperatingSystem.IsWindows()) return;
        try
        {
            File.SetUnixFileMode(dir,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            if (!Directory.Exists(dir)) return;
            foreach (var file in Directory.GetFiles(dir))
            {
                File.SetUnixFileMode(file,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }
        catch
        {
            // Best-effort restore so the temp directory can be deleted.
        }
    }

    static long TotalLogBytes(string dir) => LogRetention.MeasureLogs(dir).TotalBytes;

    static void WriteRepeated(string path, int length, byte value)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        var buffer = new byte[81920];
        for (var i = 0; i < buffer.Length; i++) buffer[i] = value;
        var remaining = length;
        while (remaining > 0)
        {
            var n = remaining > buffer.Length ? buffer.Length : remaining;
            fs.Write(buffer, 0, n);
            remaining -= n;
        }
    }

    static void WriteHeadTail(string path, int head, byte headValue, int tail, byte tailValue)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        WriteRepeated(fs, head, headValue);
        WriteRepeated(fs, tail, tailValue);
    }

    static void WriteRepeated(FileStream fs, int length, byte value)
    {
        var buffer = new byte[81920];
        for (var i = 0; i < buffer.Length; i++) buffer[i] = value;
        var remaining = length;
        while (remaining > 0)
        {
            var n = remaining > buffer.Length ? buffer.Length : remaining;
            fs.Write(buffer, 0, n);
            remaining -= n;
        }
    }
}
