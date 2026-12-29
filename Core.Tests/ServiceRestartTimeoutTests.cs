using WorkflowBoard.Core.Services;

namespace WorkflowBoard.Core.Tests;

public class ServiceRestartTimeoutTests
{
    [Fact]
    public void Estimate_uses_explicit_startTimeoutSec_override()
    {
        var svc = new ServiceDef { Cmd = "pnpm.cmd run dev", StartTimeoutSec = 90 };
        Assert.Equal(90, ServiceRuntime.EstimateStartTimeoutSec(svc));
    }

    [Theory]
    [InlineData("powershell.exe -File start-pqe-platform.ps1", 120)]
    [InlineData("pnpm.cmd run dev", 120)]
    [InlineData("npm.cmd run dev", 120)]
    [InlineData("npx next dev", 120)]
    [InlineData("D:\\AI\\postgresql17\\pgsql\\bin\\postgres.exe -D D:\\AI\\pgdata", 45)]
    [InlineData("pg_ctl.exe start -D data", 45)]
    [InlineData("minio.exe server data", 45)]
    [InlineData("uvicorn app:app --port 8000", 45)]
    [InlineData("python -m http.server 8080", 45)]
    [InlineData("redis-server.exe", 60)]
    public void Estimate_follows_command_family(string cmd, int expected)
    {
        Assert.Equal(expected, ServiceRuntime.EstimateStartTimeoutSec(new ServiceDef { Cmd = cmd }));
    }

    [Fact]
    public void Example_services_json_omits_zero_startTimeoutSec_and_roundtrips_override()
    {
        var example = new ServiceConfig().Load(Path.Combine(TestSupport.RepoRoot(), "services.example.json"));
        Assert.All(example, s => Assert.Equal(0, s.StartTimeoutSec));
        var written = ServiceConfigWriter.BuildJson(example);
        Assert.DoesNotContain("startTimeoutSec", written);

        example[1].StartTimeoutSec = 120;
        var withOverride = ServiceConfigWriter.BuildJson(example);
        Assert.Contains("\"startTimeoutSec\": 120", withOverride);

        var dir = TestSupport.TempDir();
        try
        {
            var path = Path.Combine(dir, "services.json");
            File.WriteAllText(path, withOverride);
            var loaded = new ServiceConfig().Load(path);
            Assert.Equal(120, loaded[1].StartTimeoutSec);
            Assert.Equal(0, loaded[0].StartTimeoutSec);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void StartWithDeps_writes_estimated_timeout_into_marks()
    {
        var dir = TestSupport.TempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "services.json"), """
                [
                  { "key": "web", "name": "web", "port": 3088, "cmd": "pnpm.cmd run dev", "deps": [] }
                ]
                """);
            var ports = new MapPortTable();
            var launcher = new RecordingLauncher(ports);
            var runtime = new ServiceRuntime(dir, ports, new ProcessManager(ports, launcher));
            Assert.Equal(1, runtime.StartWithDeps("web"));
            var mark = new StartMarks().Load(dir)["web"];
            Assert.Equal(120, mark.Timeout);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Stop_waits_until_delayed_port_release()
    {
        var ports = new CountdownPortTable(pid: 77, probesBeforeRelease: 3);
        var sleeps = new List<int>();
        var launcher = new DefaultProcessLauncher(
            ports,
            stopWaitTimeoutMs: 40,
            stopPollIntervalMs: 5,
            sleep: ms => sleeps.Add(ms));
        var svc = new ServiceDef { Key = "web", Port = 3088, Cmd = "noop" };

        launcher.Stop(svc, Path.GetTempPath(), ownedPid: 0, ports);

        Assert.Equal(0, ports.PidOf(3088));
        Assert.NotEmpty(sleeps);
        Assert.All(sleeps, ms => Assert.Equal(5, ms));
    }

    [Fact]
    public void RestartWithDeps_starts_after_delayed_port_release()
    {
        var dir = TestSupport.TempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "services.json"), """
                [
                  { "key": "pqe-platform", "name": "PQE", "port": 3088, "cmd": "powershell.exe -File start-pqe-platform.ps1", "deps": [] }
                ]
                """);
            var ports = new CountdownPortTable(pid: 41, probesBeforeRelease: 4);
            var inner = new DefaultProcessLauncher(
                ports,
                stopWaitTimeoutMs: 50,
                stopPollIntervalMs: 5,
                sleep: _ => { });
            var launcher = new HybridLauncher(inner, ports);
            var runtime = new ServiceRuntime(dir, ports, new ProcessManager(ports, launcher));

            var started = runtime.RestartWithDeps("pqe-platform");

            Assert.Equal(1, started);
            Assert.Equal(1, launcher.StartCalls);
            Assert.True(ports.PidOf(3088) > 0);
            var info = runtime.Probe(runtime.Find("pqe-platform")!);
            Assert.NotEqual("停止超时：端口 3088 仍被占用", info.FailReason);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void RestartWithDeps_fails_explicitly_when_port_stays_occupied()
    {
        var dir = TestSupport.TempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "services.json"), """
                [
                  { "key": "pqe-platform", "name": "PQE", "port": 3088, "cmd": "powershell.exe -File start-pqe-platform.ps1", "deps": [] }
                ]
                """);
            var ports = new MapPortTable(new Dictionary<int, int> { [3088] = 41 });
            var inner = new DefaultProcessLauncher(
                ports,
                stopWaitTimeoutMs: 20,
                stopPollIntervalMs: 5,
                sleep: _ => { });
            var launcher = new HybridLauncher(inner, ports);
            var runtime = new ServiceRuntime(dir, ports, new ProcessManager(ports, launcher));

            var started = runtime.RestartWithDeps("pqe-platform");

            Assert.Equal(0, started);
            Assert.Equal(0, launcher.StartCalls);
            var mark = new StartMarks().Load(dir)["pqe-platform"];
            Assert.Equal("停止超时：端口 3088 仍被占用", mark.Fail);
            Assert.True(ports.PidOf(3088) > 0);
        }
        finally { Directory.Delete(dir, true); }
    }

    sealed class RecordingLauncher : IProcessLauncher
    {
        readonly IPortTable _ports;
        public RecordingLauncher(IPortTable ports) => _ports = ports;
        public int Start(ServiceDef svc, string rootDir)
        {
            if (_ports is MapPortTable map) map.Set(svc.Port, 9);
            return 9;
        }
        public void Stop(ServiceDef svc, string rootDir, int ownedPid, IPortTable ports) { }
        public bool IsAlive(int pid) => pid > 0;
        public void KillTree(int pid) { }
    }

    sealed class HybridLauncher : IProcessLauncher
    {
        readonly DefaultProcessLauncher _inner;
        readonly IPortTable _ports;
        public int StartCalls { get; private set; }

        public HybridLauncher(DefaultProcessLauncher inner, IPortTable ports)
        {
            _inner = inner;
            _ports = ports;
        }

        public int Start(ServiceDef svc, string rootDir)
        {
            StartCalls++;
            if (_ports is MapPortTable map) map.Set(svc.Port, 88);
            if (_ports is CountdownPortTable countdown) countdown.Occupy(88);
            return 88;
        }

        public void Stop(ServiceDef svc, string rootDir, int ownedPid, IPortTable ports) =>
            _inner.Stop(svc, rootDir, ownedPid, ports);

        public bool IsAlive(int pid) => pid > 0;
        public void KillTree(int pid) => _inner.KillTree(pid);
    }

    sealed class CountdownPortTable : IPortTable
    {
        int _pid;
        int _remain;

        public CountdownPortTable(int pid, int probesBeforeRelease)
        {
            _pid = pid;
            _remain = probesBeforeRelease;
        }

        public void Occupy(int pid)
        {
            _pid = pid;
            _remain = int.MaxValue;
        }

        public IReadOnlyDictionary<int, int> Listeners() =>
            _pid > 0 ? new Dictionary<int, int> { [3088] = _pid } : new Dictionary<int, int>();

        public int PidOf(int port)
        {
            if (port != 3088 || _pid <= 0) return 0;
            if (_remain <= 0)
            {
                _pid = 0;
                return 0;
            }
            _remain--;
            return _pid;
        }
    }
}
