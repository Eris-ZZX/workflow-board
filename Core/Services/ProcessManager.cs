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
    }

    /// <summary>
    /// Shell/panel exit: detach tracking only. Never stop local services.
    /// </summary>
    public void OnShellExit()
    {
        lock (_lock) _owned.Clear();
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
    readonly Action<int> _sleep;

    public DefaultProcessLauncher(
        IPortTable ports,
        int stopWaitTimeoutMs = 10000,
        int stopPollIntervalMs = 200,
        Action<int>? sleep = null)
    {
        _ports = ports;
        _stopWaitTimeoutMs = stopWaitTimeoutMs < 0 ? 0 : stopWaitTimeoutMs;
        _stopPollIntervalMs = stopPollIntervalMs <= 0 ? 200 : stopPollIntervalMs;
        _sleep = sleep ?? Thread.Sleep;
    }

    public int Start(ServiceDef svc, string rootDir)
    {
        var logDir = Path.Combine(rootDir, "logs");
        Directory.CreateDirectory(logDir);
        var logFile = Path.Combine(logDir, svc.Key + ".log");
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
                psi = new ProcessStartInfo("/bin/sh", "-c " + ShellQuote(wrapper + " >> " + ShellQuote(logFile) + " 2>&1"))
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = string.IsNullOrEmpty(svc.Dir) ? rootDir : svc.Dir,
                };
            }

            var p = Process.Start(psi);
            return p?.Id ?? 0;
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
        _ = rootDir;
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
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch { return false; }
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
