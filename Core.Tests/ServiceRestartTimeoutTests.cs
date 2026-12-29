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

    [Fact]
    public async Task Stop_waits_until_log_file_lock_is_released()
    {
        var dir = TestSupport.TempDir();
        try
        {
            var logs = Path.Combine(dir, "logs");
            Directory.CreateDirectory(logs);
            var logFile = Path.Combine(logs, "web.log");
            File.WriteAllText(logFile, "old wrapper still writing");

            var ports = new MapPortTable();
            var launcher = new DefaultProcessLauncher(
                ports,
                stopWaitTimeoutMs: 20,
                stopPollIntervalMs: 5,
                sleep: Thread.Sleep,
                logWaitTimeoutMs: 2000,
                logPollIntervalMs: 20);
            var svc = new ServiceDef { Key = "web", Port = 3088, Cmd = "noop" };

            // FileShare.None models an exclusive leftover writer. On Windows, cmd.exe
            // ">>" uses FileShare.Read, which also blocks the WaitForLogUnlocked probe.
            using var held = new FileStream(logFile, FileMode.Open, FileAccess.Write, FileShare.None);
            var stop = Task.Run(() => launcher.Stop(svc, dir, ownedPid: 0, ports));
            var finishedEarly = await Task.WhenAny(stop, Task.Delay(120)) == stop;
            Assert.False(finishedEarly, "Stop returned while the previous wrapper still held the log");
            held.Dispose();
            await stop.WaitAsync(TimeSpan.FromSeconds(2));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Probe_fails_immediately_when_wrapper_exits_nonzero()
    {
        var dir = TestSupport.TempDir();
        try
        {
            var cmd = Compat.IsWindows() ? "exit /b 1" : "exit 1";
            File.WriteAllText(Path.Combine(dir, "services.json"),
                "[{\"key\":\"web\",\"name\":\"web\",\"port\":3088,\"cmd\":\"" + cmd + "\",\"deps\":[]}]");
            var ports = new MapPortTable();
            var launcher = new DefaultProcessLauncher(ports, sleep: _ => { }, logWaitTimeoutMs: 50, logPollIntervalMs: 10);
            var runtime = new ServiceRuntime(dir, ports, new ProcessManager(ports, launcher));
            Assert.Equal(1, runtime.StartWithDeps("web"));

            ServiceInfo? info = null;
            for (var i = 0; i < 40; i++)
            {
                info = runtime.Probe(runtime.Find("web")!);
                if (info.Kind == ServiceKind.Error) break;
                Thread.Sleep(50);
            }

            Assert.NotNull(info);
            Assert.Equal(ServiceKind.Error, info!.Kind);
            Assert.Contains("进程提前退出（退出码 1）", info.FailReason);
            Assert.DoesNotContain("启动超时", info.FailReason);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Probe_keeps_starting_when_wrapper_exits_zero_before_port_is_ready()
    {
        var dir = TestSupport.TempDir();
        try
        {
            var cmd = Compat.IsWindows() ? "exit /b 0" : "exit 0";
            File.WriteAllText(Path.Combine(dir, "services.json"),
                "[{\"key\":\"pg17\",\"name\":\"pg\",\"port\":5432,\"cmd\":\"" + cmd + "\",\"deps\":[]}]");
            var ports = new MapPortTable();
            var launcher = new DefaultProcessLauncher(ports, sleep: _ => { }, logWaitTimeoutMs: 50, logPollIntervalMs: 10);
            var processes = new ProcessManager(ports, launcher);
            var runtime = new ServiceRuntime(dir, ports, processes);
            Assert.Equal(1, runtime.StartWithDeps("pg17"));

            var sawExit = false;
            for (var i = 0; i < 40; i++)
            {
                if (processes.TryGetExitCode("pg17", out var code) && code == 0)
                {
                    sawExit = true;
                    break;
                }
                Thread.Sleep(50);
            }
            Assert.True(sawExit);

            var info = runtime.Probe(runtime.Find("pg17")!);
            Assert.Equal(ServiceKind.Starting, info.Kind);
            Assert.True(string.IsNullOrEmpty(info.FailReason));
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
        public bool TryGetExitCode(int pid, out int exitCode) { exitCode = 0; return false; }
        public void ForgetProcess(int pid) { }
        public void ReleaseTrackedProcesses() { }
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
        public bool TryGetExitCode(int pid, out int exitCode) { exitCode = 0; return false; }
        public void ForgetProcess(int pid) { }
        public void ReleaseTrackedProcesses() { }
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
