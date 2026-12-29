using System.Diagnostics;
using System.Text;

namespace WorkflowBoard.Core.Services;

/// <summary>
/// Starts/stops local services. Status is decided by port probing, not a daemon.
/// Shell/panel exit must never stop any local service; reopen adopts by port probe.
/// Explicit Stop still kills the process tree. Owned PIDs are tracked only for the current session.
/// </summary>
public sealed class ProcessManager
{
    readonly IPortTable _ports;
    readonly IProcessLauncher _launcher;
    readonly Dictionary<string, int> _owned = new(StringComparer.OrdinalIgnoreCase);
    readonly object _lock = new();

    public ProcessManager(IPortTable? ports = null, IProcessLauncher? launcher = null)
    {
        _ports = ports ?? PortTable.CreateDefault();
        _launcher = launcher ?? new DefaultProcessLauncher(_ports);
    }

    public int OwnedPid(string key)
    {
        lock (_lock) return _owned.TryGetValue(key, out var pid) ? pid : 0;
    }

    public List<string> OwnedKeys
    {
        get { lock (_lock) return _owned.Keys.ToList(); }
    }

    public bool IsOwned(string key)
    {
        lock (_lock) return _owned.ContainsKey(key);
    }

    /// <summary>Adopt already-listening services after the shell restarts. Does not start or stop anything.</summary>
    public void AdoptRunning(IEnumerable<ServiceDef> services)
    {
        foreach (var svc in services)
        {
            if (svc.Port <= 0) continue;
            var pid = _ports.PidOf(svc.Port);
            if (pid > 0)
            {
                lock (_lock) _owned[svc.Key] = pid;
            }
        }
    }

    public int Start(ServiceDef svc, string rootDir)
    {
        if (svc is null || string.IsNullOrEmpty(svc.Cmd)) return 0;
        if (_ports.PidOf(svc.Port) > 0) return 0;
        var pid = _launcher.Start(svc, rootDir);
        if (pid > 0)
        {
            lock (_lock) _owned[svc.Key] = pid;
        }
        return pid;
    }

    public void Stop(ServiceDef svc, string rootDir)
    {
        if (svc is null) return;
        var owned = OwnedPid(svc.Key);
        _launcher.Stop(svc, rootDir, owned, _ports);
        lock (_lock) _owned.Remove(svc.Key);
        if (owned > 0) _launcher.ForgetProcess(owned);
    }

    public bool TryGetExitCode(string key, out int exitCode)
    {
        exitCode = 0;
        var pid = OwnedPid(key);
        if (pid <= 0) return false;
        return _launcher.TryGetExitCode(pid, out exitCode);
    }

    /// <summary>
    /// Shell/panel exit: detach tracking only. Never stop local services.
    /// </summary>
    public void OnShellExit()
    {
        lock (_lock) _owned.Clear();
        _launcher.ReleaseTrackedProcesses();
    }

    /// <summary>Kept for API familiarity; Phase 1 semantics equal <see cref="OnShellExit"/>.</summary>
    public int StopAllOwned(IEnumerable<ServiceDef> all)
    {
        _ = all;
        OnShellExit();
        return 0;
    }

    public void Prune()
    {
        lock (_lock)
        {
            var dead = _owned.Where(kv => !_launcher.IsAlive(kv.Value)).Select(kv => kv.Key).ToList();
            foreach (var k in dead) _owned.Remove(k);
        }
    }
}

public sealed class DefaultProcessLauncher : IProcessLauncher
{
    readonly IPortTable _ports;
    readonly int _stopWaitTimeoutMs;
    readonly int _stopPollIntervalMs;
    readonly int _logWaitTimeoutMs;
    readonly int _logPollIntervalMs;
    readonly Action<int> _sleep;
    readonly Dictionary<int, Process> _started = new();
    readonly object _startedLock = new();

    public DefaultProcessLauncher(
        IPortTable ports,
        int stopWaitTimeoutMs = 10000,
        int stopPollIntervalMs = 200,
        Action<int>? sleep = null,
        int logWaitTimeoutMs = 5000,
        int logPollIntervalMs = 100)
    {
        _ports = ports;
        _stopWaitTimeoutMs = stopWaitTimeoutMs < 0 ? 0 : stopWaitTimeoutMs;
        _stopPollIntervalMs = stopPollIntervalMs <= 0 ? 200 : stopPollIntervalMs;
        _logWaitTimeoutMs = logWaitTimeoutMs < 0 ? 0 : logWaitTimeoutMs;
        _logPollIntervalMs = logPollIntervalMs <= 0 ? 100 : logPollIntervalMs;
        _sleep = sleep ?? Thread.Sleep;
    }

    public int Start(ServiceDef svc, string rootDir)
    {
        var logDir = Path.Combine(rootDir, "logs");
        Directory.CreateDirectory(logDir);
        var logFile = Path.Combine(logDir, svc.Key + ".log");
        WaitForLogUnlocked(logFile, _logWaitTimeoutMs, _logPollIntervalMs, _sleep);
        LogRetention.RotateIfNeeded(logFile);

        try
        {
            ProcessStartInfo psi;
            if (Compat.IsWindows())
            {
                var wrapper = Path.Combine(logDir, "_run_" + svc.Key + ".bat");
                var sb = new StringBuilder();
                sb.AppendLine("@echo off");
                sb.AppendLine("chcp 65001 >nul");
                if (svc.Env != null)
                    foreach (var kv in svc.Env)
                        sb.AppendLine("set \"" + kv.Key + "=" + kv.Value + "\"");
                if (!string.IsNullOrEmpty(svc.Dir))
                    sb.AppendLine("cd /d \"" + svc.Dir + "\"");
                sb.AppendLine("(");
                sb.AppendLine("  echo [launcher] " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " starting " + svc.Key);
                sb.AppendLine("  " + svc.Cmd);
                sb.AppendLine(") >> \"" + logFile + "\" 2>&1");
                File.WriteAllText(wrapper, sb.ToString(), new UTF8Encoding(false));
                psi = new ProcessStartInfo("cmd.exe", "/c \"" + wrapper + "\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    WorkingDirectory = string.IsNullOrEmpty(svc.Dir) ? rootDir : svc.Dir,
                };
            }
            else
            {
                var wrapper = Path.Combine(logDir, "_run_" + svc.Key + ".sh");
                var sb = new StringBuilder();
                sb.AppendLine("#!/bin/sh");
                sb.AppendLine("exec >> " + ShellQuote(logFile) + " 2>&1");
                if (svc.Env != null)
                    foreach (var kv in svc.Env)
                        sb.AppendLine("export " + kv.Key + "=" + ShellQuote(kv.Value));
                if (!string.IsNullOrEmpty(svc.Dir))
                    sb.AppendLine("cd " + ShellQuote(svc.Dir));
                sb.AppendLine("echo \"[launcher] $(date '+%Y-%m-%d %H:%M:%S') starting " + svc.Key + "\"");
                sb.AppendLine(svc.Cmd);
                File.WriteAllText(wrapper, sb.ToString(), new UTF8Encoding(false));
#if !NETFRAMEWORK
                if (!OperatingSystem.IsWindows())
                {
                    try { File.SetUnixFileMode(wrapper, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute); }
                    catch { /* ignore on platforms without unix modes */ }
                }
#endif
#if NETFRAMEWORK
                psi = new ProcessStartInfo("/bin/sh", wrapper.IndexOf(' ') >= 0 ? "\"" + wrapper + "\"" : wrapper);
#else
                psi = new ProcessStartInfo("/bin/sh");
                psi.ArgumentList.Add(wrapper);
#endif
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.WorkingDirectory = string.IsNullOrEmpty(svc.Dir) ? rootDir : svc.Dir;
            }

            var p = Process.Start(psi);
            if (p is null) return 0;
            RememberProcess(p);
            return p.Id;
        }
        catch
        {
            return 0;
        }
    }

    public void Stop(ServiceDef svc, string rootDir, int ownedPid, IPortTable ports)
    {
        if (!string.IsNullOrEmpty(svc.StopCmd))
        {
            try
            {
                var psi = Compat.IsWindows()
                    ? new ProcessStartInfo("cmd.exe", "/c " + svc.StopCmd)
                    : new ProcessStartInfo("/bin/sh", "-c " + ShellQuote(svc.StopCmd));
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                var p = Process.Start(psi);
                p?.WaitForExit(15000);
            }
            catch { /* ignore */ }
        }

        if (ownedPid > 0) KillTree(ownedPid);

        if (svc.Port > 0)
            WaitForPortRelease(svc.Port, ports);

        var logFile = Path.Combine(rootDir ?? "", "logs", svc.Key + ".log");
        WaitForLogUnlocked(logFile, _logWaitTimeoutMs, _logPollIntervalMs, _sleep);
        if (ownedPid > 0) ForgetProcess(ownedPid);
    }

    public static bool WaitForLogUnlocked(string logFile, int maxWaitMs, int pollIntervalMs, Action<int> sleep)
    {
        if (string.IsNullOrEmpty(logFile) || !File.Exists(logFile)) return true;
        if (maxWaitMs < 0) maxWaitMs = 0;
        if (pollIntervalMs <= 0) pollIntervalMs = 100;
        sleep ??= Thread.Sleep;

        var waited = 0;
        while (true)
        {
            try
            {
                using (new FileStream(logFile, FileMode.Open, FileAccess.Write, FileShare.Read))
                {
                }
                return true;
            }
            catch (IOException)
            {
                if (waited >= maxWaitMs) return false;
                var step = pollIntervalMs;
                if (waited + step > maxWaitMs) step = maxWaitMs - waited;
                if (step <= 0) return false;
                sleep(step);
                waited += step;
            }
        }
    }

    void WaitForPortRelease(int port, IPortTable ports)
    {
        var waited = 0;
        var lastPid = 0;
        var polls = 0;
        while (true)
        {
            var pid = ports.PidOf(port);
            if (pid <= 0) return;

            polls++;
            if (lastPid == 0 || pid != lastPid || polls > 1)
                KillTree(pid);
            lastPid = pid;

            if (waited >= _stopWaitTimeoutMs) return;
            var step = _stopPollIntervalMs;
            if (waited + step > _stopWaitTimeoutMs)
                step = _stopWaitTimeoutMs - waited;
            if (step <= 0) return;
            _sleep(step);
            waited += step;
        }
    }

    public bool IsAlive(int pid)
    {
        if (pid <= 0) return false;
        lock (_startedLock)
        {
            if (_started.TryGetValue(pid, out var tracked))
            {
                try { return !tracked.HasExited; }
                catch { return false; }
            }
        }
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch { return false; }
    }

    public bool TryGetExitCode(int pid, out int exitCode)
    {
        exitCode = 0;
        if (pid <= 0) return false;
        lock (_startedLock)
        {
            if (_started.TryGetValue(pid, out var tracked))
            {
                try
                {
                    if (!tracked.HasExited) return false;
                    exitCode = tracked.ExitCode;
                    return true;
                }
                catch { return false; }
            }
        }

        try
        {
            using var p = Process.GetProcessById(pid);
            if (!p.HasExited) return false;
            exitCode = p.ExitCode;
            return true;
        }
        catch { return false; }
    }

    public void ForgetProcess(int pid)
    {
        if (pid <= 0) return;
        lock (_startedLock)
        {
            if (!_started.TryGetValue(pid, out var tracked)) return;
            _started.Remove(pid);
            try { tracked.Dispose(); } catch { /* already gone */ }
        }
    }

    public void ReleaseTrackedProcesses()
    {
        lock (_startedLock)
        {
            foreach (var tracked in _started.Values)
            {
                try { tracked.Dispose(); } catch { /* already gone */ }
            }
            _started.Clear();
        }
    }

    void RememberProcess(Process process)
    {
        lock (_startedLock)
        {
            if (_started.TryGetValue(process.Id, out var previous))
            {
                try { previous.Dispose(); } catch { /* replace stale handle */ }
            }
            _started[process.Id] = process;
        }
    }

    public void KillTree(int pid)
    {
        if (pid <= 0) return;
        try
        {
            if (Compat.IsWindows())
            {
                var psi = new ProcessStartInfo("taskkill.exe", "/F /T /PID " + pid)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                };
                var p = Process.Start(psi);
                p?.WaitForExit(8000);
            }
            else
            {
                try
                {
                    using var p = Process.GetProcessById(pid);
#if NETFRAMEWORK
                    p.Kill();
#else
                    p.Kill(entireProcessTree: true);
#endif
                    p.WaitForExit(8000);
                }
                catch { /* already gone */ }
            }
        }
        catch { /* ignore */ }
    }

    static string ShellQuote(string s) => "'" + s.Replace("'", "'\"'\"'") + "'";
}
