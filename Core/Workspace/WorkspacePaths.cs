namespace WorkflowBoard.Core.Workspace;

/// <summary>
/// Locates the repo root, repos.yaml, and services.json without hard-coding personal paths.
/// services.json order: AISPACE_SERVICES_JSON → repo/cwd services.json → missing (friendly, non-fatal).
/// </summary>
public static class WorkspacePaths
{
    public const string ServicesJsonEnv = "AISPACE_SERVICES_JSON";
    public const string RepoRootEnv = "WORKFLOW_BOARD_ROOT";

    public static string FindRepoRoot(string? startDir = null)
    {
        var env = Environment.GetEnvironmentVariable(RepoRootEnv);
        if (!string.IsNullOrWhiteSpace(env) && Directory.Exists(env))
            return Path.GetFullPath(env);

        foreach (var seed in Seeds(startDir))
        {
            var dir = new DirectoryInfo(seed);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "repos.yaml"))
                    || File.Exists(Path.Combine(dir.FullName, "WorkflowBoard.sln")))
                    return dir.FullName;
                dir = dir.Parent;
            }
        }

        return Path.GetFullPath(startDir ?? Directory.GetCurrentDirectory());
    }

    public static string ReposYamlPath(string? repoRoot = null) =>
        Path.Combine(repoRoot ?? FindRepoRoot(), "repos.yaml");

    public static ServicesJsonLocation ResolveServicesJson(string? repoRoot = null, string? cwd = null)
    {
        var env = Environment.GetEnvironmentVariable(ServicesJsonEnv);
        if (!string.IsNullOrWhiteSpace(env))
        {
            var full = Path.GetFullPath(env);
            return new ServicesJsonLocation(full, File.Exists(full), "env");
        }

        var root = repoRoot ?? FindRepoRoot();
        var atRoot = Path.Combine(root, "services.json");
        if (File.Exists(atRoot))
            return new ServicesJsonLocation(atRoot, true, "repo");

        var work = Path.GetFullPath(cwd ?? Directory.GetCurrentDirectory());
        var atCwd = Path.Combine(work, "services.json");
        if (!string.Equals(atCwd, atRoot, StringComparison.OrdinalIgnoreCase) && File.Exists(atCwd))
            return new ServicesJsonLocation(atCwd, true, "cwd");

        return new ServicesJsonLocation(atRoot, false, "missing");
    }

    public static string ServicesRootDir(ServicesJsonLocation location)
    {
        var dir = Path.GetDirectoryName(location.Path);
        return string.IsNullOrEmpty(dir) ? Directory.GetCurrentDirectory() : dir;
    }

    static IEnumerable<string> Seeds(string? startDir)
    {
        if (!string.IsNullOrWhiteSpace(startDir)) yield return Path.GetFullPath(startDir);
        yield return Directory.GetCurrentDirectory();
        yield return AppContext.BaseDirectory;
    }
}

public readonly record struct ServicesJsonLocation(string Path, bool Exists, string Source)
{
    public string MissingHint =>
        Exists
            ? ""
            : "未找到 services.json。可设置环境变量 AISPACE_SERVICES_JSON，或在维护弹窗中新建 / 导入服务清单。";
}
