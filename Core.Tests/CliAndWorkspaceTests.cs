using WorkflowBoard.Core.Cli;
using WorkflowBoard.Core.Services;
using WorkflowBoard.Core.Workspace;

namespace WorkflowBoard.Core.Tests;

public class CliAndWorkspaceTests
{
    [Fact]
    public void Parse_empty_is_gui()
    {
        var req = ServiceCli.Parse(Array.Empty<string>());
        Assert.Equal(CliCommand.Gui, req.Command);
        Assert.True(req.IsGui);
    }

    [Theory]
    [InlineData("--test-open", CliCommand.TestOpen)]
    [InlineData("status", CliCommand.Status)]
    [InlineData("list", CliCommand.List)]
    [InlineData("--help", CliCommand.Help)]
    public void Parse_flag_commands(string arg, CliCommand expected)
    {
        var req = ServiceCli.Parse(new[] { arg });
        Assert.Equal(expected, req.Command);
        Assert.Null(req.Error);
    }

    [Theory]
    [InlineData("--start", "pg17", CliCommand.Start)]
    [InlineData("start", "PostgreSQL 17", CliCommand.Start)]
    [InlineData("--stop", "pg17", CliCommand.Stop)]
    [InlineData("--restart", "sample-web", CliCommand.Restart)]
    public void Parse_targeted_commands(string verb, string target, CliCommand expected)
    {
        var req = ServiceCli.Parse(new[] { verb, target });
        Assert.Equal(expected, req.Command);
        Assert.Equal(target, req.Target);
    }

    [Fact]
    public void Parse_start_without_target_is_invalid()
    {
        var req = ServiceCli.Parse(new[] { "--start" });
        Assert.Equal(CliCommand.Invalid, req.Command);
        Assert.Contains("key", req.Error);
    }

    [Fact]
    public void Parse_unknown_is_invalid()
    {
        var req = ServiceCli.Parse(new[] { "--nope" });
        Assert.Equal(CliCommand.Invalid, req.Command);
        Assert.Equal(2, ServiceCli.Execute(req, DummyRuntime()).ExitCode);
    }

    [Fact]
    public void Execute_status_prints_port_pid_table()
    {
        var dir = TestSupport.TempDir();
        try
        {
            File.Copy(Path.Combine(TestSupport.RepoRoot(), "services.example.json"), Path.Combine(dir, "services.json"));
            var ports = new MapPortTable();
            ports.Set(5432, 4242);
            var runtime = new ServiceRuntime(dir, ports, new ProcessManager(ports, new NoopLauncher()));
            var result = ServiceCli.Execute(ServiceCli.Parse(new[] { "--test-open" }), runtime);
            Assert.Equal(0, result.ExitCode);
            Assert.Contains("pg17", result.Output);
            Assert.Contains("5432", result.Output);
            Assert.Contains("4242", result.Output);
            Assert.Contains("running", result.Output);
            Assert.Contains("sample-web", result.Output);
            Assert.Contains("stopped", result.Output);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Execute_start_stop_restart_by_key_or_name()
    {
        var dir = TestSupport.TempDir();
        try
        {
            File.Copy(Path.Combine(TestSupport.RepoRoot(), "services.example.json"), Path.Combine(dir, "services.json"));
            var ports = new MapPortTable();
            var launcher = new RecordingLauncher();
            var runtime = new ServiceRuntime(dir, ports, new ProcessManager(ports, launcher));

            var start = ServiceCli.Execute(ServiceCli.Parse(new[] { "--start", "Sample Web App" }), runtime);
            Assert.Equal(0, start.ExitCode);
            Assert.Contains("pg17", launcher.Started);
            Assert.Contains("sample-web", launcher.Started);

            ports.Set(5432, 11);
            ports.Set(3005, 22);
            var stop = ServiceCli.Execute(ServiceCli.Parse(new[] { "stop", "pg17" }), runtime);
            Assert.Equal(0, stop.ExitCode);
            Assert.Contains("sample-web", launcher.Stopped);
            Assert.Contains("pg17", launcher.Stopped);

            var missing = ServiceCli.Execute(ServiceCli.Parse(new[] { "--restart", "no-such" }), runtime);
            Assert.Equal(1, missing.ExitCode);
            Assert.Contains("未找到服务", missing.Output);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Find_matches_key_or_name()
    {
        var dir = TestSupport.TempDir();
        try
        {
            File.Copy(Path.Combine(TestSupport.RepoRoot(), "services.example.json"), Path.Combine(dir, "services.json"));
            var runtime = new ServiceRuntime(dir, new MapPortTable(), new ProcessManager(new MapPortTable(), new NoopLauncher()));
            Assert.Equal("pg17", runtime.Find("pg17")?.Key);
            Assert.Equal("pg17", runtime.Find("PostgreSQL 17")?.Key);
            Assert.Null(runtime.Find("missing"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Services_json_env_overrides_repo_path()
    {
        var dir = TestSupport.TempDir();
        var previous = Environment.GetEnvironmentVariable(WorkspacePaths.ServicesJsonEnv);
        try
        {
            var custom = Path.Combine(dir, "custom-services.json");
            File.WriteAllText(custom, "[]");
            Environment.SetEnvironmentVariable(WorkspacePaths.ServicesJsonEnv, custom);
            var loc = WorkspacePaths.ResolveServicesJson(dir);
            Assert.True(loc.Exists);
            Assert.Equal("env", loc.Source);
            Assert.Equal(Path.GetFullPath(custom), loc.Path);
        }
        finally
        {
            Environment.SetEnvironmentVariable(WorkspacePaths.ServicesJsonEnv, previous);
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Missing_services_json_is_non_fatal_hint()
    {
        var dir = TestSupport.TempDir();
        var previous = Environment.GetEnvironmentVariable(WorkspacePaths.ServicesJsonEnv);
        try
        {
            Environment.SetEnvironmentVariable(WorkspacePaths.ServicesJsonEnv, null);
            var loc = WorkspacePaths.ResolveServicesJson(dir, dir);
            Assert.False(loc.Exists);
            Assert.Equal("missing", loc.Source);
            Assert.Contains("services.json", loc.MissingHint);
        }
        finally
        {
            Environment.SetEnvironmentVariable(WorkspacePaths.ServicesJsonEnv, previous);
            Directory.Delete(dir, true);
        }
    }

    static ServiceRuntime DummyRuntime()
    {
        var dir = TestSupport.TempDir();
        return new ServiceRuntime(dir, new MapPortTable(), new ProcessManager(new MapPortTable(), new NoopLauncher()));
    }

    sealed class NoopLauncher : IProcessLauncher
    {
        public int Start(ServiceDef svc, string rootDir) => 1;
        public void Stop(ServiceDef svc, string rootDir, int ownedPid, IPortTable ports) { }
        public bool IsAlive(int pid) => false;
        public void KillTree(int pid) { }
        public bool TryGetExitCode(int pid, out int exitCode) { exitCode = 0; return false; }
        public void ForgetProcess(int pid) { }
        public void ReleaseTrackedProcesses() { }
    }

    sealed class RecordingLauncher : IProcessLauncher
    {
        public List<string> Started { get; } = new();
        public List<string> Stopped { get; } = new();
        public int Start(ServiceDef svc, string rootDir)
        {
            Started.Add(svc.Key);
            return 100 + Started.Count;
        }
        public void Stop(ServiceDef svc, string rootDir, int ownedPid, IPortTable ports) => Stopped.Add(svc.Key);
        public bool IsAlive(int pid) => pid > 0;
        public void KillTree(int pid) { }
        public bool TryGetExitCode(int pid, out int exitCode) { exitCode = 0; return false; }
        public void ForgetProcess(int pid) { }
        public void ReleaseTrackedProcesses() { }
    }
}
