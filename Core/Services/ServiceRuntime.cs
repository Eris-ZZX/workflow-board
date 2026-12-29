namespace WorkflowBoard.Core.Services;

/// <summary>
/// Dependency order, port-based status, and start/stop orchestration.
/// </summary>
public sealed class ServiceRuntime
{
    readonly ServiceConfig _config = new();
    readonly StartMarks _marks = new();
    readonly IPortTable _ports;
    readonly ProcessManager _processes;
    readonly string _rootDir;
    readonly string _configPath;

    public ServiceRuntime(string rootDir, IPortTable? ports = null, ProcessManager? processes = null, string? configPath = null)
    {
        _rootDir = rootDir;
        _ports = ports ?? PortTable.CreateDefault();
        _processes = processes ?? new ProcessManager(_ports);
        _configPath = configPath ?? Path.Combine(rootDir, "services.json");
    }

    public string LastError => _config.LastError;
    public ProcessManager Processes => _processes;
    public IPortTable Ports => _ports;
    public string RootDir => _rootDir;
    public string ConfigPath => _configPath;

    public List<ServiceDef> Load() => _config.Load(_configPath);

    public ServiceDef? Find(string keyOrName)
    {
        if (string.IsNullOrWhiteSpace(keyOrName)) return null;
        var defs = Load();
        return defs.FirstOrDefault(d => string.Equals(d.Key, keyOrName, StringComparison.OrdinalIgnoreCase))
            ?? defs.FirstOrDefault(d => string.Equals(d.Name, keyOrName, StringComparison.OrdinalIgnoreCase));
    }

    public List<ServiceDef> StartOrder(IReadOnlyList<ServiceDef> defs)
    {
        var byKey = defs.ToDictionary(d => d.Key, StringComparer.OrdinalIgnoreCase);
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var order = new List<ServiceDef>();

        void Visit(ServiceDef svc)
        {
            if (!visited.Add(svc.Key)) return;
            if (!visiting.Add(svc.Key)) return;
            foreach (var dep in svc.Deps)
            {
                if (byKey.TryGetValue(dep, out var d)) Visit(d);
            }
            visiting.Remove(svc.Key);
            order.Add(svc);
        }

        foreach (var svc in defs) Visit(svc);
        return order;
    }

    public List<ServiceDef> StopOrder(IReadOnlyList<ServiceDef> defs) =>
        StartOrder(defs).AsEnumerable().Reverse().ToList();

    public ServiceInfo Probe(ServiceDef svc)
    {
        var pid = svc.Port > 0 ? _ports.PidOf(svc.Port) : 0;
        var portOpen = pid > 0;
        var marks = _marks.Load(_rootDir);
        marks.TryGetValue(svc.Key, out var mark);

        var info = new ServiceInfo
        {
            Key = svc.Key,
            Name = svc.Name,
            Description = svc.Description,
            Port = svc.Port,
            PortOpen = portOpen,
            Deps = svc.Deps.ToList(),
            Pid = pid,
            IsRunning = portOpen,
        };

        if (portOpen)
        {
            info.Status = "running";
            _marks.Clear(_rootDir, svc.Key);
            return info;
        }

        if (mark != null && !string.IsNullOrEmpty(mark.Fail))
        {
            info.Status = "failed";
            info.FailReason = mark.Fail!;
            return info;
        }

        if (mark != null && !string.IsNullOrEmpty(mark.StartedAt))
        {
            info.Status = "starting";
            info.StartTimeout = mark.Timeout;
            if (_processes.TryGetExitCode(svc.Key, out var exitCode) && exitCode != 0)
            {
                info.Status = "failed";
                info.FailReason = "进程提前退出（退出码 " + exitCode + "）";
                _marks.Fail(_rootDir, svc.Key, info.FailReason);
                return info;
            }
            if (DateTime.TryParse(mark.StartedAt, out var started) && mark.Timeout > 0
                && (DateTime.Now - started).TotalSeconds > mark.Timeout)
            {
                info.Status = "failed";
                info.FailReason = "启动超时";
                _marks.Fail(_rootDir, svc.Key, info.FailReason);
            }
            return info;
        }

        info.Status = "stopped";
        return info;
    }

    public List<ServiceInfo> Snapshot()
    {
        var defs = Load();
        _processes.AdoptRunning(defs);
        return defs.Select(Probe).ToList();
    }

    public static int EstimateStartTimeoutSec(ServiceDef svc)
    {
        if (svc is null) return 60;
        if (svc.StartTimeoutSec > 0) return svc.StartTimeoutSec;

        var cmd = svc.Cmd ?? "";
        if (ContainsAny(cmd, "next", "npm", "pnpm", "vite", "yarn", "powershell", ".ps1", "start-"))
            return 120;
        if (ContainsAny(cmd, "postgres", "pg_ctl", "minio"))
            return 45;
        if (ContainsAny(cmd, "uvicorn", "python") || cmd.IndexOf("py ", StringComparison.OrdinalIgnoreCase) >= 0)
            return 45;
        return 60;
    }

    public int StartWithDeps(string key, int timeoutSec = 0)
    {
        var defs = Load();
        var order = StartOrder(defs);
        var target = defs.FirstOrDefault(d => string.Equals(d.Key, key, StringComparison.OrdinalIgnoreCase));
        if (target is null) return 0;
        var needed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { target.Key };
        CollectDeps(target, defs, needed);
        var started = 0;
        foreach (var svc in order.Where(s => needed.Contains(s.Key)))
        {
            if (_ports.PidOf(svc.Port) > 0) continue;
            var timeout = timeoutSec > 0 ? timeoutSec : EstimateStartTimeoutSec(svc);
            _marks.Begin(_rootDir, svc.Key, timeout);
            if (_processes.Start(svc, _rootDir) > 0) started++;
        }
        return started;
    }

    public int RestartWithDeps(string key, int timeoutSec = 0)
    {
        var target = Find(key);
        if (target is null) return 0;
        _processes.Stop(target, _rootDir);
        if (target.Port > 0 && _ports.PidOf(target.Port) > 0)
        {
            _marks.Fail(_rootDir, target.Key, "停止超时：端口 " + target.Port + " 仍被占用");
            return 0;
        }
        _marks.Clear(_rootDir, target.Key);
        return StartWithDeps(target.Key, timeoutSec);
    }

    public int StartAll(int timeoutSec = 0)
    {
        var started = 0;
        foreach (var svc in StartOrder(Load()))
            started += StartWithDeps(svc.Key, timeoutSec);
        return started;
    }

    public void StopAll()
    {
        foreach (var svc in StopOrder(Load()))
        {
            _processes.Stop(svc, _rootDir);
            _marks.Clear(_rootDir, svc.Key);
        }
    }

    public void StopWithDependents(string key)
    {
        var defs = Load();
        var dependents = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { key };
        bool added;
        do
        {
            added = false;
            foreach (var svc in defs)
            {
                if (svc.Deps.Any(d => dependents.Contains(d)) && dependents.Add(svc.Key))
                    added = true;
            }
        } while (added);

        foreach (var svc in StopOrder(defs).Where(s => dependents.Contains(s.Key)))
        {
            _processes.Stop(svc, _rootDir);
            _marks.Clear(_rootDir, svc.Key);
        }
    }

    static bool ContainsAny(string cmd, params string[] tokens)
    {
        foreach (var token in tokens)
        {
            if (cmd.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
        }
        return false;
    }

    static void CollectDeps(ServiceDef svc, List<ServiceDef> defs, HashSet<string> needed)
    {
        foreach (var dep in svc.Deps)
        {
            if (!needed.Add(dep)) continue;
            var d = defs.FirstOrDefault(x => string.Equals(x.Key, dep, StringComparison.OrdinalIgnoreCase));
            if (d != null) CollectDeps(d, defs, needed);
        }
    }
}
