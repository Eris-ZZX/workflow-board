namespace WorkflowBoard.Core.Services;

public enum ServiceKind { Running, Starting, Stopped, Error }

public sealed class ServiceDef
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Group { get; set; } = "";
    public int Port { get; set; }
    public string Dir { get; set; } = "";
    public string Cmd { get; set; } = "";
    public string StopCmd { get; set; } = "";
    public Dictionary<string, string> Env { get; set; } = new(StringComparer.Ordinal);
    public List<string> Deps { get; set; } = new();
    /// <summary>Optional start timeout override in seconds. 0 means estimate from the command.</summary>
    public int StartTimeoutSec { get; set; }
}

public sealed class ServiceInfo
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public int Port { get; set; }
    public bool PortOpen { get; set; }
    public List<string> Deps { get; set; } = new();
    public string Status { get; set; } = "";
    public string Ready { get; set; } = "-";
    public bool HasProbe { get; set; }
    public int Pid { get; set; }
    public bool IsRunning { get; set; }
    public string FailReason { get; set; } = "";
    public int StartTimeout { get; set; }

    public ServiceKind Kind
    {
        get
        {
            var st = (Status ?? "").ToLowerInvariant();
            if (st == "running")
            {
                if (HasProbe && Ready != "Ready") return ServiceKind.Starting;
                if (Port > 0 && !PortOpen) return ServiceKind.Starting;
                return ServiceKind.Running;
            }
            if (st is "pending" or "starting" or "launching") return ServiceKind.Starting;
            if (st is "failed" or "error") return ServiceKind.Error;
            if (!string.IsNullOrEmpty(FailReason)) return ServiceKind.Error;
            return ServiceKind.Stopped;
        }
    }
}

public interface IPortTable
{
    IReadOnlyDictionary<int, int> Listeners();
    int PidOf(int port);
}

public interface IProcessLauncher
{
    int Start(ServiceDef svc, string rootDir);
    void Stop(ServiceDef svc, string rootDir, int ownedPid, IPortTable ports);
    bool IsAlive(int pid);
    void KillTree(int pid);
    bool TryGetExitCode(int pid, out int exitCode);
    void ForgetProcess(int pid);
    void ReleaseTrackedProcesses();
}
