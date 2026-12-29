namespace WorkflowBoard;

public enum ServicePreviewOperation
{
    None,
    Starting,
    Stopping,
    Restarting,
}

public enum ServicePreviewDotKind
{
    Running,
    Stopped,
    Transition,
}

/// <summary>
/// Toolbar copy, enablement, and reload triggers for preview-page start / stop / restart.
/// </summary>
public static class ServicePreviewControlState
{
    public static ServicePreviewControlSnapshot Compute(string? kindKey, ServicePreviewOperation operation)
    {
        var kind = kindKey ?? "stopped";
        var running = kind == "running";
        var starting = kind == "starting";
        var stopped = kind is "stopped" or "error";
        var busy = operation != ServicePreviewOperation.None || starting;

        var primaryLabel = operation switch
        {
            ServicePreviewOperation.Starting => "启动中…",
            ServicePreviewOperation.Stopping => "停止中…",
            ServicePreviewOperation.Restarting => "重启中…",
            _ when starting => "启动中…",
            _ when running => "停止",
            _ => "启动",
        };

        var restartLabel = operation == ServicePreviewOperation.Restarting ? "重启中…" : "重启";
        var primaryEnabled = !busy && (running || stopped);
        var restartEnabled = running && !busy;
        var primaryIsStop = running && operation == ServicePreviewOperation.None && !starting;

        var dot = busy || starting
            ? ServicePreviewDotKind.Transition
            : running
                ? ServicePreviewDotKind.Running
                : ServicePreviewDotKind.Stopped;

        var primaryTip = operation switch
        {
            ServicePreviewOperation.Starting => "正在启动当前服务",
            ServicePreviewOperation.Stopping => "正在停止当前服务",
            ServicePreviewOperation.Restarting => "正在重启当前服务",
            _ when starting => "服务正在启动",
            _ when running => "停止当前服务",
            _ => "启动当前服务",
        };

        var restartTip = operation == ServicePreviewOperation.Restarting
            ? "正在重启当前服务"
            : restartEnabled
                ? "重启当前服务"
                : "服务运行中才可重启";

        return new ServicePreviewControlSnapshot(
            primaryLabel,
            restartLabel,
            primaryEnabled,
            restartEnabled,
            primaryIsStop,
            dot,
            primaryTip,
            restartTip);
    }

    /// <summary>
    /// After start or restart, reload the preview once the 2s probe reports running.
    /// Keep the in-page URL; do not force the entry page.
    /// </summary>
    public static bool ShouldReloadWhenRunning(
        ServicePreviewOperation operation,
        string? previousKind,
        string? currentKind)
    {
        if (currentKind != "running") return false;
        if (operation is not (ServicePreviewOperation.Starting or ServicePreviewOperation.Restarting))
            return false;
        return previousKind != "running" || operation == ServicePreviewOperation.Restarting;
    }

    public static ServicePreviewOperation Settle(
        ServicePreviewOperation operation,
        string? kindKey)
    {
        var kind = kindKey ?? "stopped";
        return operation switch
        {
            ServicePreviewOperation.Starting when kind is "running" or "error" =>
                ServicePreviewOperation.None,
            ServicePreviewOperation.Stopping when kind is "stopped" or "error" =>
                ServicePreviewOperation.None,
            ServicePreviewOperation.Restarting when kind is "running" or "error" =>
                ServicePreviewOperation.None,
            _ => operation,
        };
    }
}

public readonly struct ServicePreviewControlSnapshot
{
    public ServicePreviewControlSnapshot(
        string primaryLabel,
        string restartLabel,
        bool primaryEnabled,
        bool restartEnabled,
        bool primaryIsStop,
        ServicePreviewDotKind dot,
        string primaryTip,
        string restartTip)
    {
        PrimaryLabel = primaryLabel;
        RestartLabel = restartLabel;
        PrimaryEnabled = primaryEnabled;
        RestartEnabled = restartEnabled;
        PrimaryIsStop = primaryIsStop;
        Dot = dot;
        PrimaryTip = primaryTip;
        RestartTip = restartTip;
    }

    public string PrimaryLabel { get; }
    public string RestartLabel { get; }
    public bool PrimaryEnabled { get; }
    public bool RestartEnabled { get; }
    public bool PrimaryIsStop { get; }
    public ServicePreviewDotKind Dot { get; }
    public string PrimaryTip { get; }
    public string RestartTip { get; }
}
