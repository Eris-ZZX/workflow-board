using WorkflowBoard;

namespace WorkflowBoard.Desktop.Tests;

public class ServicePreviewControlStateTests
{
    [Fact]
    public void Running_idle_shows_stop_and_enables_restart()
    {
        var ui = ServicePreviewControlState.Compute("running", ServicePreviewOperation.None);
        Assert.Equal("停止", ui.PrimaryLabel);
        Assert.Equal("重启", ui.RestartLabel);
        Assert.True(ui.PrimaryEnabled);
        Assert.True(ui.RestartEnabled);
        Assert.True(ui.PrimaryIsStop);
        Assert.Equal(ServicePreviewDotKind.Running, ui.Dot);
        Assert.Equal("停止服务", ui.PrimaryTip);
        Assert.Equal("重启服务", ui.RestartTip);
    }

    [Fact]
    public void Stopped_idle_shows_start_and_disables_restart()
    {
        var ui = ServicePreviewControlState.Compute("stopped", ServicePreviewOperation.None);
        Assert.Equal("启动", ui.PrimaryLabel);
        Assert.True(ui.PrimaryEnabled);
        Assert.False(ui.RestartEnabled);
        Assert.False(ui.PrimaryIsStop);
        Assert.Equal(ServicePreviewDotKind.Stopped, ui.Dot);
        Assert.Equal("启动服务", ui.PrimaryTip);
    }

    [Fact]
    public void Error_is_treated_as_stopped_for_start()
    {
        var ui = ServicePreviewControlState.Compute("error", ServicePreviewOperation.None);
        Assert.Equal("启动", ui.PrimaryLabel);
        Assert.True(ui.PrimaryEnabled);
        Assert.False(ui.RestartEnabled);
        Assert.Equal(ServicePreviewDotKind.Stopped, ui.Dot);
    }

    [Theory]
    [InlineData(ServicePreviewOperation.Starting, "启动中…")]
    [InlineData(ServicePreviewOperation.Stopping, "停止中…")]
    [InlineData(ServicePreviewOperation.Restarting, "重启中…")]
    public void Busy_operations_disable_both_buttons(ServicePreviewOperation operation, string label)
    {
        var ui = ServicePreviewControlState.Compute("running", operation);
        Assert.Equal(label, ui.PrimaryLabel);
        Assert.False(ui.PrimaryEnabled);
        Assert.False(ui.RestartEnabled);
        Assert.Equal(ServicePreviewDotKind.Transition, ui.Dot);
        Assert.Equal(label, ui.PrimaryTip);
        if (operation == ServicePreviewOperation.Restarting)
        {
            Assert.Equal("重启中…", ui.RestartLabel);
            Assert.Equal("重启中…", ui.RestartTip);
        }
    }

    [Fact]
    public void Probe_starting_disables_controls_even_without_a_local_operation()
    {
        var ui = ServicePreviewControlState.Compute("starting", ServicePreviewOperation.None);
        Assert.Equal("启动中…", ui.PrimaryLabel);
        Assert.False(ui.PrimaryEnabled);
        Assert.False(ui.RestartEnabled);
        Assert.Equal(ServicePreviewDotKind.Transition, ui.Dot);
    }

    [Fact]
    public void Reload_after_start_waits_until_the_probe_reports_running()
    {
        Assert.False(ServicePreviewControlState.ShouldReloadWhenRunning(
            ServicePreviewOperation.Starting, "stopped", "starting"));
        Assert.True(ServicePreviewControlState.ShouldReloadWhenRunning(
            ServicePreviewOperation.Starting, "starting", "running"));
        Assert.False(ServicePreviewControlState.ShouldReloadWhenRunning(
            ServicePreviewOperation.None, "starting", "running"));
        Assert.False(ServicePreviewControlState.ShouldReloadWhenRunning(
            ServicePreviewOperation.Stopping, "running", "stopped"));
    }

    [Fact]
    public void Reload_after_restart_fires_when_the_service_is_running_again()
    {
        Assert.True(ServicePreviewControlState.ShouldReloadWhenRunning(
            ServicePreviewOperation.Restarting, "starting", "running"));
        Assert.True(ServicePreviewControlState.ShouldReloadWhenRunning(
            ServicePreviewOperation.Restarting, "running", "running"));
        Assert.False(ServicePreviewControlState.ShouldReloadWhenRunning(
            ServicePreviewOperation.Restarting, "running", "starting"));
    }

    [Fact]
    public void Settle_clears_the_operation_only_after_a_terminal_probe()
    {
        Assert.Equal(
            ServicePreviewOperation.Starting,
            ServicePreviewControlState.Settle(ServicePreviewOperation.Starting, "starting"));
        Assert.Equal(
            ServicePreviewOperation.Starting,
            ServicePreviewControlState.Settle(ServicePreviewOperation.Starting, "stopped"));
        Assert.Equal(
            ServicePreviewOperation.None,
            ServicePreviewControlState.Settle(ServicePreviewOperation.Starting, "running"));
        Assert.Equal(
            ServicePreviewOperation.None,
            ServicePreviewControlState.Settle(ServicePreviewOperation.Stopping, "stopped"));
        Assert.Equal(
            ServicePreviewOperation.Restarting,
            ServicePreviewControlState.Settle(ServicePreviewOperation.Restarting, "starting"));
        Assert.Equal(
            ServicePreviewOperation.None,
            ServicePreviewControlState.Settle(ServicePreviewOperation.Restarting, "running"));
    }
}
