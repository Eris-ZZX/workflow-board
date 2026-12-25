namespace WorkflowBoard;

/// <summary>
/// WPF-free motion plans for the desktop shell. Playback lives in <see cref="UiMotionPlayer"/>.
/// Durations stay in 120–160ms and only theme-independent properties are described.
/// </summary>
public enum UiMotionKind
{
    View,
    List,
    Detail,
    Log,
    Window,
    Thumb,
    Press,
}

public readonly record struct UiMotionPlan(
    bool Animate,
    double FromOpacity,
    double ToOpacity,
    double FromY,
    double ToY,
    double FromScale,
    double ToScale,
    int DurationMs,
    string Easing);

public static class UiMotion
{
    public const int MinDurationMs = 120;
    public const int MaxDurationMs = 160;
    public const double ThumbIdleOpacity = 0.38;
    public const double ThumbActiveOpacity = 0.85;
    public const double PressScale = 0.985;
    public const string CubicEase = "CubicEase";
    public const string QuadraticEase = "QuadraticEase";

    public static bool ShouldAnimate(bool clientAreaAnimation) => clientAreaAnimation;

    public static UiMotionPlan Plan(UiMotionKind kind, bool clientAreaAnimation)
    {
        var rest = Rest(kind);
        if (!ShouldAnimate(clientAreaAnimation))
            return rest with { Animate = false, DurationMs = 0 };

        return kind switch
        {
            UiMotionKind.View => Enter(0, 1, 6, 0, 150, CubicEase),
            UiMotionKind.List => Enter(0.4, 1, 4, 0, 130, CubicEase),
            UiMotionKind.Detail => Enter(0.35, 1, 5, 0, 140, CubicEase),
            UiMotionKind.Log => Enter(0.4, 1, 4, 0, 130, CubicEase),
            UiMotionKind.Window => Enter(0, 1, 4, 0, 130, CubicEase),
            UiMotionKind.Thumb => new(true, ThumbIdleOpacity, ThumbActiveOpacity, 0, 0, 1, 1, 120, QuadraticEase),
            UiMotionKind.Press => new(true, 1, 1, 0, 0, 1, PressScale, 120, QuadraticEase),
            _ => rest,
        };
    }

    public static UiMotionPlan ThumbPlan(bool active, bool clientAreaAnimation)
    {
        var from = active ? ThumbIdleOpacity : ThumbActiveOpacity;
        var to = active ? ThumbActiveOpacity : ThumbIdleOpacity;
        if (!ShouldAnimate(clientAreaAnimation))
            return new(false, to, to, 0, 0, 1, 1, 0, QuadraticEase);
        return new(true, from, to, 0, 0, 1, 1, 120, QuadraticEase);
    }

    public static UiMotionPlan PressPlan(bool pressed, bool clientAreaAnimation)
    {
        var from = pressed ? 1 : PressScale;
        var to = pressed ? PressScale : 1;
        if (!ShouldAnimate(clientAreaAnimation))
            return new(false, 1, 1, 0, 0, to, to, 0, QuadraticEase);
        return new(true, 1, 1, 0, 0, from, to, 120, QuadraticEase);
    }

    public static (double Opacity, double OffsetY, double Scale) FinalPose(UiMotionKind kind) =>
        kind == UiMotionKind.Thumb
            ? (ThumbIdleOpacity, 0, 1)
            : (1, 0, 1);

    static UiMotionPlan Rest(UiMotionKind kind)
    {
        var pose = FinalPose(kind);
        return new(false, pose.Opacity, pose.Opacity, pose.OffsetY, pose.OffsetY, pose.Scale, pose.Scale, 0, CubicEase);
    }

    static UiMotionPlan Enter(double fromOpacity, double toOpacity, double fromY, double toY, int durationMs, string easing) =>
        new(true, fromOpacity, toOpacity, fromY, toY, 1, 1, durationMs, easing);
}

/// <summary>
/// Tracks repeated triggers so a later play always owns the final pose.
/// </summary>
public sealed class UiMotionSession
{
    public int Generation { get; private set; }
    public double Opacity { get; private set; } = 1;
    public double OffsetY { get; private set; }
    public double Scale { get; private set; } = 1;
    public UiMotionKind Kind { get; private set; } = UiMotionKind.View;

    public int Begin(UiMotionKind kind, bool clientAreaAnimation)
    {
        Generation++;
        Kind = kind;
        var plan = UiMotion.Plan(kind, clientAreaAnimation);
        if (!plan.Animate)
        {
            SnapFinal();
            return Generation;
        }

        Opacity = plan.FromOpacity;
        OffsetY = plan.FromY;
        Scale = plan.FromScale;
        return Generation;
    }

    public bool Complete(int generation)
    {
        if (generation != Generation) return false;
        SnapFinal();
        return true;
    }

    public void SnapFinal()
    {
        var pose = UiMotion.FinalPose(Kind);
        Opacity = pose.Opacity;
        OffsetY = pose.OffsetY;
        Scale = pose.Scale;
    }
}
