using WorkflowBoard;

namespace WorkflowBoard.Desktop.Tests;

public class UiMotionTests
{
    [Theory]
    [InlineData(UiMotionKind.View, 150)]
    [InlineData(UiMotionKind.List, 130)]
    [InlineData(UiMotionKind.Detail, 140)]
    [InlineData(UiMotionKind.Log, 130)]
    [InlineData(UiMotionKind.Window, 130)]
    [InlineData(UiMotionKind.Thumb, 120)]
    [InlineData(UiMotionKind.Press, 120)]
    public void Enabled_plans_stay_within_the_short_duration_window(UiMotionKind kind, int expectedMs)
    {
        var plan = UiMotion.Plan(kind, clientAreaAnimation: true);
        Assert.True(plan.Animate);
        Assert.Equal(expectedMs, plan.DurationMs);
        Assert.InRange(plan.DurationMs, UiMotion.MinDurationMs, UiMotion.MaxDurationMs);
        Assert.Contains(plan.Easing, new[] { UiMotion.CubicEase, UiMotion.QuadraticEase });
    }

    [Fact]
    public void Disabled_client_animation_snaps_to_the_final_pose()
    {
        foreach (UiMotionKind kind in Enum.GetValues<UiMotionKind>())
        {
            var plan = UiMotion.Plan(kind, clientAreaAnimation: false);
            var pose = UiMotion.FinalPose(kind);
            Assert.False(plan.Animate);
            Assert.Equal(0, plan.DurationMs);
            Assert.Equal(pose.Opacity, plan.ToOpacity);
            Assert.Equal(pose.OffsetY, plan.ToY);
            Assert.Equal(pose.Scale, plan.ToScale);
        }

        var session = new UiMotionSession();
        session.Begin(UiMotionKind.View, clientAreaAnimation: false);
        Assert.Equal(1, session.Opacity);
        Assert.Equal(0, session.OffsetY);
        Assert.Equal(1, session.Scale);
    }

    [Fact]
    public void Repeated_triggers_keep_the_latest_generation_and_final_pose()
    {
        var session = new UiMotionSession();
        var first = session.Begin(UiMotionKind.View, clientAreaAnimation: true);
        Assert.Equal(0, session.Opacity);
        Assert.Equal(6, session.OffsetY);

        var second = session.Begin(UiMotionKind.List, clientAreaAnimation: true);
        Assert.NotEqual(first, second);
        Assert.False(session.Complete(first));
        Assert.Equal(0.4, session.Opacity);
        Assert.Equal(4, session.OffsetY);

        Assert.True(session.Complete(second));
        Assert.Equal(1, session.Opacity);
        Assert.Equal(0, session.OffsetY);
        Assert.Equal(1, session.Scale);

        var third = session.Begin(UiMotionKind.Detail, clientAreaAnimation: true);
        session.SnapFinal();
        Assert.True(session.Complete(third));
        Assert.Equal(1, session.Opacity);
        Assert.Equal(0, session.OffsetY);
    }

    [Fact]
    public void Thumb_and_press_plans_toggle_without_throwing()
    {
        var hover = UiMotion.ThumbPlan(active: true, clientAreaAnimation: true);
        var idle = UiMotion.ThumbPlan(active: false, clientAreaAnimation: true);
        Assert.Equal(UiMotion.ThumbActiveOpacity, hover.ToOpacity);
        Assert.Equal(UiMotion.ThumbIdleOpacity, idle.ToOpacity);

        var down = UiMotion.PressPlan(pressed: true, clientAreaAnimation: true);
        var up = UiMotion.PressPlan(pressed: false, clientAreaAnimation: false);
        Assert.Equal(UiMotion.PressScale, down.ToScale);
        Assert.Equal(1, up.ToScale);
        Assert.False(up.Animate);
    }
}
