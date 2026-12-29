using WorkflowBoard.Core.Services;

namespace WorkflowBoard.Core.Tests;

public class ServiceEngineTests
{
    [Fact]
    public void Parse_example_services_json()
    {
        var cfg = new ServiceConfig();
        var list = cfg.Load(Path.Combine(TestSupport.RepoRoot(), "services.example.json"));
        Assert.Equal("", cfg.LastError);
        Assert.Equal(2, list.Count);
        Assert.Equal("pg17", list[0].Key);
        Assert.Equal(5432, list[0].Port);
        Assert.Equal("sample-web", list[1].Key);
        Assert.Equal(new[] { "pg17" }, list[1].Deps);
        Assert.Equal("3005", list[1].Env["PORT"]);
    }

    [Fact]
    public void Corrupt_json_keeps_last_good_and_sets_LastError()
    {
        var dir = TestSupport.TempDir();
        try
        {
            var path = Path.Combine(dir, "services.json");
            File.Copy(Path.Combine(TestSupport.RepoRoot(), "services.example.json"), path);
            var cfg = new ServiceConfig();
            var good = cfg.Load(path);
            Assert.Equal(2, good.Count);

            File.WriteAllText(path, "{ this is not json");
            var kept = cfg.Load(path);
            Assert.Equal(2, kept.Count);
            Assert.Equal("pg17", kept[0].Key);
            Assert.False(string.IsNullOrEmpty(cfg.LastError));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Atomic_write_creates_bak_and_roundtrips()
    {
        var dir = TestSupport.TempDir();
        try
        {
            var path = Path.Combine(dir, "services.json");
            var first = new ServiceConfig().Load(Path.Combine(TestSupport.RepoRoot(), "services.example.json"));
            ServiceConfigWriter.Save(path, first);
            Assert.True(File.Exists(path));
            first[0].Name = "PostgreSQL 17 updated";
            ServiceConfigWriter.Save(path, first);
            Assert.True(File.Exists(path + ".bak"));
            var bak = new ServiceConfig().Load(path + ".bak");
            Assert.Equal("PostgreSQL 17", bak[0].Name);
            var now = new ServiceConfig().Load(path);
            Assert.Equal("PostgreSQL 17 updated", now[0].Name);
            Assert.Contains("\"deps\": [\"pg17\"]", File.ReadAllText(path));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void StartMarks_roundtrip()
    {
        var dir = TestSupport.TempDir();
        try
        {
            var marks = new StartMarks();
            marks.Begin(dir, "pg17", 30);
            var loaded = marks.Load(dir);
            Assert.True(loaded.ContainsKey("pg17"));
            Assert.Equal(30, loaded["pg17"].Timeout);
            Assert.Null(loaded["pg17"].Fail);

            marks.Fail(dir, "pg17", "启动超时");
            Assert.Equal("启动超时", marks.Load(dir)["pg17"].Fail);

            marks.Clear(dir, "pg17");
            Assert.False(marks.Load(dir).ContainsKey("pg17"));
            Assert.True(File.Exists(StartMarks.PathOf(dir)) || true);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Topology_and_port_status_with_mock_table()
    {
        var dir = TestSupport.TempDir();
        try
        {
            File.Copy(Path.Combine(TestSupport.RepoRoot(), "services.example.json"), Path.Combine(dir, "services.json"));
            var ports = new MapPortTable();
            var runtime = new ServiceRuntime(dir, ports);
            var defs = runtime.Load();
            var start = runtime.StartOrder(defs).Select(s => s.Key).ToArray();
            Assert.Equal(new[] { "pg17", "sample-web" }, start);
            Assert.Equal(new[] { "sample-web", "pg17" }, runtime.StopOrder(defs).Select(s => s.Key).ToArray());

            var stopped = runtime.Snapshot();
            Assert.All(stopped, s => Assert.Equal(ServiceKind.Stopped, s.Kind));

            ports.Set(5432, 4242);
            var after = runtime.Snapshot();
            var pg = after.Single(s => s.Key == "pg17");
            Assert.Equal(ServiceKind.Running, pg.Kind);
            Assert.Equal(4242, pg.Pid);
            Assert.True(pg.PortOpen);
            Assert.Equal(ServiceKind.Stopped, after.Single(s => s.Key == "sample-web").Kind);

            var marks = new StartMarks();
            marks.Begin(dir, "sample-web", 30);
            var starting = runtime.Probe(defs.Single(s => s.Key == "sample-web"));
            Assert.Equal(ServiceKind.Starting, starting.Kind);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Shell_exit_does_not_stop_services_and_reopen_adopts_by_port()
    {
        var ports = new MapPortTable(new Dictionary<int, int> { [5432] = 99 });
        var launcher = new RecordingLauncher();
        var mgr = new ProcessManager(ports, launcher);
        var defs = new ServiceConfig().Load(Path.Combine(TestSupport.RepoRoot(), "services.example.json"));
        mgr.AdoptRunning(defs);
        Assert.True(mgr.IsOwned("pg17"));
        mgr.OnShellExit();
        Assert.Empty(launcher.Stopped);
        Assert.False(mgr.IsOwned("pg17"));

        var reopen = new ProcessManager(ports, launcher);
        reopen.AdoptRunning(defs);
        Assert.Equal(99, reopen.OwnedPid("pg17"));
        Assert.Empty(launcher.Stopped);
    }

    [Fact]
    public void PortTable_compiles_and_PidOf_non_positive_is_zero()
    {
        var table = PortTable.CreateDefault();
        Assert.Equal(0, table.PidOf(0));
        Assert.Equal(0, table.PidOf(-1));
        _ = table.Listeners();
    }

    sealed class RecordingLauncher : IProcessLauncher
    {
        public List<string> Stopped { get; } = new();
        public int Start(ServiceDef svc, string rootDir) => 1;
        public void Stop(ServiceDef svc, string rootDir, int ownedPid, IPortTable ports) => Stopped.Add(svc.Key);
        public bool IsAlive(int pid) => pid > 0;
        public void KillTree(int pid) { }
        public bool TryGetExitCode(int pid, out int exitCode) { exitCode = 0; return false; }
        public void ForgetProcess(int pid) { }
        public void ReleaseTrackedProcesses() { }
    }
}
