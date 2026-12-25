using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace WorkflowBoard;

/// <summary>
/// Plays the short Opacity / Translate / Scale transitions described by <see cref="UiMotion"/>.
/// Repeated triggers stop the previous clock and land on the final pose.
/// </summary>
public static class UiMotionPlayer
{
    static readonly ConditionalWeakTable<FrameworkElement, ElementMotion> Motions = new();
    static bool _installed;

    public static bool ClientAnimationsEnabled => SystemParameters.ClientAreaAnimation;

    public static void Install()
    {
        if (_installed) return;
        _installed = true;

        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnWindowLoaded));
        EventManager.RegisterClassHandler(typeof(Thumb), UIElement.MouseEnterEvent, new MouseEventHandler(OnThumbEnter), true);
        EventManager.RegisterClassHandler(typeof(Thumb), UIElement.MouseLeaveEvent, new MouseEventHandler(OnThumbLeave), true);
        EventManager.RegisterClassHandler(typeof(Thumb), Thumb.DragStartedEvent, new DragStartedEventHandler(OnThumbDragStarted));
        EventManager.RegisterClassHandler(typeof(Thumb), Thumb.DragCompletedEvent, new DragCompletedEventHandler(OnThumbDragCompleted));
        EventManager.RegisterClassHandler(typeof(Button), UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnButtonDown), true);
        EventManager.RegisterClassHandler(typeof(Button), UIElement.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler(OnButtonUp), true);
        EventManager.RegisterClassHandler(typeof(Button), UIElement.MouseLeaveEvent, new MouseEventHandler(OnButtonLeave), true);
    }

    public static void PlayEnter(FrameworkElement? element, UiMotionKind kind)
    {
        if (element is null) return;
        if (!UiMotionHostPolicy.CanAnimateElement(element.Name) || ContainsHwndHost(element))
            return;

        var motion = Motions.GetValue(element, static _ => new ElementMotion());
        var token = motion.Session.Begin(kind, ClientAnimationsEnabled);
        var plan = UiMotion.Plan(kind, ClientAnimationsEnabled);
        StopClocks(element, motion);
        EnsureTransforms(element, motion);

        if (!plan.Animate)
        {
            FinishEnter(element, motion, kind, token);
            return;
        }

        element.Opacity = plan.FromOpacity;
        motion.Translate.Y = plan.FromY;
        motion.Scale.ScaleX = plan.FromScale;
        motion.Scale.ScaleY = plan.FromScale;

        var duration = TimeSpan.FromMilliseconds(plan.DurationMs);
        var easing = CreateEase(plan.Easing);
        var opacity = CreateDouble(plan.FromOpacity, plan.ToOpacity, duration, easing);
        var offset = CreateDouble(plan.FromY, plan.ToY, duration, easing);
        opacity.Completed += (_, _) =>
        {
            if (!motion.Session.Complete(token)) return;
            FinishEnter(element, motion, kind, token);
        };
        element.BeginAnimation(UIElement.OpacityProperty, opacity);
        motion.Translate.BeginAnimation(TranslateTransform.YProperty, offset);
    }

    public static void PlayWindowEnter(Window? window)
    {
        if (window is null) return;
        if (!UiMotionHostPolicy.CanAnimateWindow(window.GetType().Name)) return;
        if (window.Content is FrameworkElement root)
            PlayEnter(root, UiMotionKind.Window);
    }

    static void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is Window window)
            PlayWindowEnter(window);
    }

    static void FinishEnter(FrameworkElement element, ElementMotion motion, UiMotionKind kind, int token)
    {
        motion.Session.Complete(token);
        StopClocks(element, motion);
        ApplyPose(element, motion, UiMotion.FinalPose(kind));
        if (!UiMotionHostPolicy.ClearsRenderTransformAfterEnter) return;
        element.ClearValue(UIElement.RenderTransformProperty);
        element.ClearValue(UIElement.RenderTransformOriginProperty);
    }

    static void OnThumbEnter(object sender, MouseEventArgs e) => FadeThumb(sender, active: true);
    static void OnThumbLeave(object sender, MouseEventArgs e)
    {
        if (sender is Thumb { IsDragging: true }) return;
        FadeThumb(sender, active: false);
    }

    static void OnThumbDragStarted(object sender, DragStartedEventArgs e) => FadeThumb(sender, active: true);
    static void OnThumbDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (sender is Thumb { IsMouseOver: true }) return;
        FadeThumb(sender, active: false);
    }

    static void FadeThumb(object sender, bool active)
    {
        if (sender is not Thumb thumb || FindAncestor<ScrollBar>(thumb) is null) return;
        var plan = UiMotion.ThumbPlan(active, ClientAnimationsEnabled);
        thumb.BeginAnimation(UIElement.OpacityProperty, null);
        if (!plan.Animate)
        {
            thumb.Opacity = plan.ToOpacity;
            return;
        }

        var animation = CreateDouble(thumb.Opacity, plan.ToOpacity, TimeSpan.FromMilliseconds(plan.DurationMs), CreateEase(plan.Easing));
        animation.Completed += (_, _) =>
        {
            thumb.BeginAnimation(UIElement.OpacityProperty, null);
            thumb.Opacity = plan.ToOpacity;
        };
        thumb.BeginAnimation(UIElement.OpacityProperty, animation);
    }

    static void OnButtonDown(object sender, MouseButtonEventArgs e) => ScaleButton(sender, pressed: true);
    static void OnButtonUp(object sender, MouseButtonEventArgs e) => ScaleButton(sender, pressed: false);
    static void OnButtonLeave(object sender, MouseEventArgs e) => ScaleButton(sender, pressed: false);

    static void ScaleButton(object sender, bool pressed)
    {
        if (sender is not Button button || !button.IsEnabled) return;
        var motion = Motions.GetValue(button, static _ => new ElementMotion());
        EnsureTransforms(button, motion);
        var plan = UiMotion.PressPlan(pressed, ClientAnimationsEnabled);
        motion.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        motion.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        if (!plan.Animate)
        {
            motion.Scale.ScaleX = plan.ToScale;
            motion.Scale.ScaleY = plan.ToScale;
            if (!pressed) ClearPressTransform(button);
            return;
        }

        var duration = TimeSpan.FromMilliseconds(plan.DurationMs);
        var easing = CreateEase(plan.Easing);
        var scaleX = CreateDouble(motion.Scale.ScaleX, plan.ToScale, duration, easing);
        var scaleY = CreateDouble(motion.Scale.ScaleY, plan.ToScale, duration, easing);
        if (!pressed)
        {
            scaleX.Completed += (_, _) => ClearPressTransform(button);
        }
        motion.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleX);
        motion.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleY);
    }

    static void ClearPressTransform(Button button)
    {
        if (button.IsPressed) return;
        button.ClearValue(UIElement.RenderTransformProperty);
        button.ClearValue(UIElement.RenderTransformOriginProperty);
    }

    static void EnsureTransforms(FrameworkElement element, ElementMotion motion)
    {
        if (element.RenderTransform != motion.Group)
        {
            motion.Group = new TransformGroup();
            motion.Scale = new ScaleTransform(1, 1);
            motion.Translate = new TranslateTransform();
            motion.Group.Children.Add(motion.Scale);
            motion.Group.Children.Add(motion.Translate);
            element.RenderTransform = motion.Group;
            element.RenderTransformOrigin = new Point(0.5, 0.5);
        }
    }

    static void StopClocks(FrameworkElement element, ElementMotion motion)
    {
        element.BeginAnimation(UIElement.OpacityProperty, null);
        motion.Translate.BeginAnimation(TranslateTransform.YProperty, null);
        motion.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        motion.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
    }

    static void ApplyPose(FrameworkElement element, ElementMotion motion, (double Opacity, double OffsetY, double Scale) pose)
    {
        element.Opacity = pose.Opacity;
        motion.Translate.Y = pose.OffsetY;
        motion.Scale.ScaleX = pose.Scale;
        motion.Scale.ScaleY = pose.Scale;
    }

    static DoubleAnimation CreateDouble(double from, double to, TimeSpan duration, IEasingFunction easing) =>
        new(from, to, duration)
        {
            EasingFunction = easing,
            FillBehavior = FillBehavior.HoldEnd,
        };

    static IEasingFunction CreateEase(string name) =>
        name == UiMotion.QuadraticEase
            ? new QuadraticEase { EasingMode = EasingMode.EaseOut }
            : new CubicEase { EasingMode = EasingMode.EaseOut };

    static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current != null)
        {
            if (current is T match) return match;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    static bool ContainsHwndHost(DependencyObject? root)
    {
        if (root is null) return false;
        if (root is System.Windows.Interop.HwndHost) return true;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            if (ContainsHwndHost(VisualTreeHelper.GetChild(root, i)))
                return true;
        }
        return false;
    }

    sealed class ElementMotion
    {
        public UiMotionSession Session { get; } = new();
        public TransformGroup Group { get; set; } = new();
        public ScaleTransform Scale { get; set; } = new(1, 1);
        public TranslateTransform Translate { get; set; } = new();
    }
}
