using System.Text;
using WorkflowBoard.Core.Services;

namespace WorkflowBoard.Core.Cli;

/// <summary>
/// Pure CLI parse + dispatch for pc.bat and WorkflowBoard.exe.
/// GUI is the default when no service command is present.
/// </summary>
public static class ServiceCli
{
    public static CliRequest Parse(IReadOnlyList<string>? args)
    {
        var list = (args ?? Array.Empty<string>())
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .Select(a => a.Trim())
            .ToList();

        if (list.Count == 0)
            return new CliRequest { Command = CliCommand.Gui };

        var head = list[0];
        if (IsHelp(head))
            return new CliRequest { Command = CliCommand.Help };

        if (Eq(head, "--test-open") || Eq(head, "test-open"))
            return NoTarget(CliCommand.TestOpen, list);

        if (Eq(head, "--status") || Eq(head, "status"))
            return NoTarget(CliCommand.Status, list);

        if (Eq(head, "--list") || Eq(head, "list"))
            return NoTarget(CliCommand.List, list);

        if (Eq(head, "--start") || Eq(head, "start"))
            return NeedTarget(CliCommand.Start, list);

        if (Eq(head, "--stop") || Eq(head, "stop"))
            return NeedTarget(CliCommand.Stop, list);

        if (Eq(head, "--restart") || Eq(head, "restart"))
            return NeedTarget(CliCommand.Restart, list);

        return new CliRequest
        {
            Command = CliCommand.Invalid,
            Error = "未知参数: " + head + "。可用: --test-open / --start / --stop / --restart / status / list",
        };
    }

    public static CliResult Execute(CliRequest request, ServiceRuntime runtime)
    {
        if (request.Command == CliCommand.Gui)
            return new CliResult { ExitCode = 0 };

        if (request.Command == CliCommand.Help)
            return new CliResult { ExitCode = 0, Output = HelpText() };

        if (request.Command == CliCommand.Invalid)
            return new CliResult { ExitCode = 2, Output = request.Error ?? "参数无效" };

        try
        {
            return request.Command switch
            {
                CliCommand.TestOpen or CliCommand.Status or CliCommand.List => PrintTable(runtime),
                CliCommand.Start => Start(runtime, request.Target!),
                CliCommand.Stop => Stop(runtime, request.Target!),
                CliCommand.Restart => Restart(runtime, request.Target!),
                _ => new CliResult { ExitCode = 2, Output = "无法执行该命令" },
            };
        }
        catch (Exception ex)
        {
            return new CliResult { ExitCode = 1, Output = "命令失败: " + Sanitize(ex.Message) };
        }
    }

    public static string FormatStatusTable(IReadOnlyList<ServiceDef> defs, IReadOnlyList<ServiceInfo> infos)
    {
        var byKey = infos.ToDictionary(i => i.Key, StringComparer.OrdinalIgnoreCase);
        var sb = new StringBuilder();
        sb.AppendLine("KEY                  NAME                 PORT   PID     STATUS");
        foreach (var def in defs)
        {
            byKey.TryGetValue(def.Key, out var info);
            var status = KindText(info?.Kind ?? ServiceKind.Stopped);
            var pid = info is { Pid: > 0 } ? info.Pid.ToString() : "-";
            var port = def.Port > 0 ? def.Port.ToString() : "-";
            sb.Append(Pad(def.Key, 20)).Append(' ')
                .Append(Pad(def.Name, 20)).Append(' ')
                .Append(Pad(port, 6)).Append(' ')
                .Append(Pad(pid, 7)).Append(' ')
                .Append(status);
            if (!string.IsNullOrEmpty(info?.FailReason))
                sb.Append("  ").Append(info!.FailReason);
            sb.AppendLine();
        }
        if (defs.Count == 0)
            sb.AppendLine("(no services)");
        return sb.ToString().TrimEnd();
    }

    public static string HelpText() =>
        """
        WorkflowBoard CLI
          (no args)              start GUI
          --test-open | status   print port/PID table and exit
          list                   print port/PID table and exit
          --start <key|name>     start a service (and dependencies)
          --stop <key|name>      stop a service (and dependents)
          --restart <key|name>   restart a service
        """;

    static CliResult PrintTable(ServiceRuntime runtime)
    {
        var defs = runtime.Load();
        var infos = runtime.Snapshot();
        var text = FormatStatusTable(defs, infos);
        if (!string.IsNullOrEmpty(runtime.LastError))
            text += Environment.NewLine + "LastError: " + runtime.LastError;
        return new CliResult { ExitCode = 0, Output = text };
    }

    static CliResult Start(ServiceRuntime runtime, string target)
    {
        var def = runtime.Find(target);
        if (def is null)
            return new CliResult { ExitCode = 1, Output = "未找到服务: " + target };
        var n = runtime.StartWithDeps(def.Key);
        return new CliResult { ExitCode = 0, Output = $"已请求启动 {def.Key}（新拉起 {n} 个）" };
    }

    static CliResult Stop(ServiceRuntime runtime, string target)
    {
        var def = runtime.Find(target);
        if (def is null)
            return new CliResult { ExitCode = 1, Output = "未找到服务: " + target };
        runtime.StopWithDependents(def.Key);
        return new CliResult { ExitCode = 0, Output = "已请求停止 " + def.Key };
    }

    static CliResult Restart(ServiceRuntime runtime, string target)
    {
        var def = runtime.Find(target);
        if (def is null)
            return new CliResult { ExitCode = 1, Output = "未找到服务: " + target };
        runtime.RestartWithDeps(def.Key);
        return new CliResult { ExitCode = 0, Output = "已请求重启 " + def.Key };
    }

    static CliRequest NoTarget(CliCommand command, List<string> list)
    {
        if (list.Count > 1)
            return new CliRequest { Command = CliCommand.Invalid, Error = list[0] + " 不接受额外参数" };
        return new CliRequest { Command = command };
    }

    static CliRequest NeedTarget(CliCommand command, List<string> list)
    {
        if (list.Count < 2)
            return new CliRequest { Command = CliCommand.Invalid, Error = list[0] + " 需要 <key或name>" };
        if (list.Count > 2)
            return new CliRequest { Command = CliCommand.Invalid, Error = list[0] + " 只接受一个服务名" };
        return new CliRequest { Command = command, Target = list[1] };
    }

    static bool IsHelp(string s) => Eq(s, "-h") || Eq(s, "--help") || Eq(s, "help") || Eq(s, "/?");

    static bool Eq(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    static string KindText(ServiceKind kind) => kind switch
    {
        ServiceKind.Running => "running",
        ServiceKind.Starting => "starting",
        ServiceKind.Error => "error",
        _ => "stopped",
    };

    static string Pad(string value, int width)
    {
        var s = value ?? "";
        if (s.Length > width) return s.Substring(0, width);
        return s.PadRight(width);
    }

    static string Sanitize(string message) => message.Replace('\n', ' ').Replace('\r', ' ');
}
