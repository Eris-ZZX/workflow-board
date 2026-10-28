using System.Windows.Media;

namespace WorkflowBoard;

public sealed class ColumnVm
{
    public string Key { get; init; } = "";
    public string Title { get; init; } = "";
    public string ShortTitle { get; init; } = "";
    public string CountText { get; init; } = "";
    public Brush Accent { get; init; } = Accents.Fallback;
    public bool IsSelected { get; init; }
}

/// <summary>wf 状态 → 固定强调色（蓝 / 琥珀 / 紫 / 青绿 / 珊瑚）。</summary>
public static class Accents
{
    public static readonly Brush Backlog = Frozen("#4C8DFF");
    public static readonly Brush Doing = Frozen("#F0A93B");
    public static readonly Brush Review = Frozen("#A78BFA");
    public static readonly Brush Done = Frozen("#2FC7A4");
    public static readonly Brush Blocked = Frozen("#F2685E");
    public static readonly Brush Fallback = Frozen("#8A90A0");

    public static Brush For(string? key) => key switch
    {
        "backlog" => Backlog,
        "doing" => Doing,
        "review" => Review,
        "done" => Done,
        "blocked" => Blocked,
        _ => Fallback,
    };

    private static Brush Frozen(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
