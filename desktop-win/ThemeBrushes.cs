using System.Windows;
using System.Windows.Media;

namespace WorkflowBoard;

/// <summary>Looks up live theme brushes so C# view-models follow Light / DarkGlass swaps.</summary>
internal static class ThemeBrushes
{
    public static Brush Get(string key)
    {
        if (Application.Current?.TryFindResource(key) is Brush brush)
            return brush;
        return Brushes.Gray;
    }

    public static Brush Canvas => Get("UiCanvas");
    public static Brush Card => Get("UiCard");
    public static Brush Tonal => Get("UiTonal");
    public static Brush Hairline => Get("UiHairline");
    public static Brush Text => Get("UiText");
    public static Brush TextMuted => Get("UiTextMuted");
    public static Brush TextFaint => Get("UiTextFaint");
    public static Brush Accent => Get("UiAccent");
    public static Brush Danger => Get("UiDanger");
    public static Brush DangerSoft => Get("UiDangerSoft");
    public static Brush SelectedRow => Get("UiSelectedRow");
    public static Brush SelectedRowStroke => Get("UiSelectedRowStroke");
    public static Brush RunningCard => Get("UiRunningCard");
    public static Brush DotRunning => Get("UiDotRunning");
    public static Brush DotStarting => Get("UiDotStarting");
    public static Brush DotStopped => Get("UiDotStopped");
    public static Brush DotError => Get("UiDotError");
    public static Brush SvcDotRunning => Get("UiSvcDotRunning");
    public static Brush SvcDotRunningHalo => Get("UiSvcDotRunningHalo");
    public static Brush SvcDotStarting => Get("UiSvcDotStarting");
    public static Brush SvcDotError => Get("UiSvcDotError");
    public static Brush SvcDotStopped => Get("UiSvcDotStopped");
    public static Brush RowSelectedBg => Get("UiRowSelectedBg");
    public static Brush PortBadgeBg => Get("UiPortBadgeBg");
    public static Brush PortBadgeFg => Get("UiPortBadgeFg");
    public static Brush PortBadgeSelectedBg => Get("UiPortBadgeSelectedBg");
    public static Brush PortBadgeSelectedFg => Get("UiPortBadgeSelectedFg");
    public static Brush Hover => Get("UiHover");
    public static Brush LogError => Get("UiLogError");
    public static Brush WfBacklog => Get("UiWfBacklog");
    public static Brush WfDoing => Get("UiWfDoing");
    public static Brush WfReview => Get("UiWfReview");
    public static Brush WfReviewed => Get("UiWfReviewed");
    public static Brush WfBlocked => Get("UiWfBlocked");
    public static Brush WfDone => Get("UiWfDone");
    public static Brush WfBacklogSoft => Get("UiWfBacklogSoft");
    public static Brush WfDoingSoft => Get("UiWfDoingSoft");
    public static Brush WfReviewSoft => Get("UiWfReviewSoft");
    public static Brush WfReviewedSoft => Get("UiWfReviewedSoft");
    public static Brush WfBlockedSoft => Get("UiWfBlockedSoft");
    public static Brush WfDoneSoft => Get("UiWfDoneSoft");
    public static Brush RailSelected => Get("UiRailSelected");
    public static Brush RailSelectedStroke => Get("UiRailSelectedStroke");
    public static Brush OnAccentSoft => Get("UiOnAccentSoft");
    public static Brush TypeBugBg => Get("UiTypeBugBg");
    public static Brush TypeBugFg => Get("UiTypeBugFg");
    public static Brush TypeFeatBg => Get("UiTypeFeatBg");
    public static Brush TypeFeatFg => Get("UiTypeFeatFg");
    public static Brush TypeChoreBg => Get("UiTypeChoreBg");
    public static Brush TypeChoreFg => Get("UiTypeChoreFg");

    public static Brush TypeBg(string? issueType) => IssueTypeBoard.GroupKey(issueType) switch
    {
        IssueTypeBoard.Bug => TypeBugBg,
        IssueTypeBoard.Feat => TypeFeatBg,
        IssueTypeBoard.Chore => TypeChoreBg,
        _ => Tonal,
    };

    public static Brush TypeFg(string? issueType) => IssueTypeBoard.GroupKey(issueType) switch
    {
        IssueTypeBoard.Bug => TypeBugFg,
        IssueTypeBoard.Feat => TypeFeatFg,
        IssueTypeBoard.Chore => TypeChoreFg,
        _ => TextMuted,
    };

    public static Brush AccentFor(string columnKey) => columnKey switch
    {
        "doing" => WfDoing,
        "review" => WfReview,
        "reviewed" => WfReviewed,
        "blocked" => WfBlocked,
        "done" => WfDone,
        _ => WfBacklog,
    };

    public static Brush SoftFor(string columnKey) => columnKey switch
    {
        "doing" => WfDoingSoft,
        "review" => WfReviewSoft,
        "reviewed" => WfReviewedSoft,
        "blocked" => WfBlockedSoft,
        "done" => WfDoneSoft,
        _ => WfBacklogSoft,
    };
}
