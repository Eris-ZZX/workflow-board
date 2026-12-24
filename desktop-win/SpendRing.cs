using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Media;
using WorkflowBoard.Core.Spend;

namespace WorkflowBoard;

/// <summary>自绘圆环的数据。弧长 = 已用/限额，超过 100% 画满并改用警示色。</summary>
public sealed class SpendRingVm
{
    public string Caption { get; init; } = "";
    public string PercentText { get; init; } = "—";
    public string ToolTipText { get; init; } = "";
    public Brush Stroke { get; init; } = Brushes.Gray;
    public Brush LabelBrush { get; init; } = Brushes.White;
    public Geometry Arc { get; init; } = Geometry.Empty;
}

/// <summary>圆环几何与配色。不引用图表库，只画一条圆弧。</summary>
internal static class SpendRings
{
    internal const double Size = 26;
    const double Thickness = 3;

    static readonly string[] Palette =
    {
        "#0B57D0",
        "#0A3818",
        "#452B00",
        "#041E49",
        "#8C1D18",
    };

    internal static SpendRingVm CursorPlaceholder() =>
        Build("Cursor", null, false, "Cursor 总花费 / 限额", 0);

    internal static SpendRingVm FromSpend(CursorSpendSnapshot spend)
    {
        if (!spend.Ok)
            return FromSpendFailure(spend.Error ?? spend.Code ?? "花费拉取失败");

        var total = spend.TotalSpend ?? Add(spend.GrokBotSpend, spend.CursorSpend);
        var percent = spend.Percent ?? PercentOf(total, spend.SpendLimit);
        var tip = new StringBuilder();
        tip.Append("Cursor 总花费 ").Append(Money(total));
        if (spend.SpendLimit is null)
            tip.Append(" · 未设限额");
        else
            tip.Append(" / 限额 ").Append(Money(spend.SpendLimit)).Append('（').Append(PercentLabel(percent)).Append('）');
        if (!string.IsNullOrWhiteSpace(spend.Text))
            tip.Append('\n').Append(spend.Text);
        if (spend.Stale)
            tip.Append("\n上次成功结果（stale）");
        return Build("Cursor", percent, false, tip.ToString(), 0);
    }

    internal static SpendRingVm FromSpendFailure(string message) =>
        Build("Cursor", null, true, "花费不可用：" + message, 0);

    internal static SpendRingVm FromGateway(GatewayBalanceItem item, int index)
    {
        var name = string.IsNullOrWhiteSpace(item.Name) ? "网关" : item.Name;
        if (!item.Ok)
        {
            var msg = string.IsNullOrWhiteSpace(item.Error) ? "网关余额不可用" : item.Error!;
            return Build(name, null, true, name + "\n" + msg, index + 1);
        }

        var tip = new StringBuilder();
        tip.Append(name).Append('\n').Append("已用 ").Append(Money(item.Used));
        if (item.Limit is null)
            tip.Append(" · 未设上限");
        else
        {
            tip.Append(" / 上限 ").Append(Money(item.Limit))
                .Append('（').Append(PercentLabel(item.Percent)).Append('）')
                .Append('\n').Append("剩余 ").Append(Money(item.Remaining));
        }
        return Build(name, item.Percent, false, tip.ToString(), index + 1);
    }

    internal static SpendRingVm GatewayError(string message) =>
        Build("网关", null, true, string.IsNullOrWhiteSpace(message) ? "网关余额拉取失败" : message, 1);

    static SpendRingVm Build(string caption, double? percent, bool failed, string tip, int paletteIndex)
    {
        var danger = failed || percent is >= 100;
        return new SpendRingVm
        {
            Caption = caption,
            PercentText = CenterText(percent),
            ToolTipText = tip,
            Stroke = BrushOf(failed || percent is >= 100 ? "#8C1D18" : percent is >= 80 ? "#452B00" : Palette[paletteIndex % Palette.Length]),
            LabelBrush = BrushOf(danger ? "#8C1D18" : "#1B1B1F"),
            Arc = ArcFor(percent),
        };
    }

    internal static Geometry ArcFor(double? percent)
    {
        if (percent is null || percent <= 0.05 || double.IsNaN(percent.Value) || double.IsInfinity(percent.Value))
            return Geometry.Empty;
        var sweep = Math.Min(percent.Value, 100) / 100.0 * 359.9;
        var radius = (Size - Thickness) / 2.0;
        var c = Size / 2.0;
        var start = -Math.PI / 2.0;
        var end = start + sweep * Math.PI / 180.0;
        var p0 = new Point(c + radius * Math.Cos(start), c + radius * Math.Sin(start));
        var p1 = new Point(c + radius * Math.Cos(end), c + radius * Math.Sin(end));
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(p0, isFilled: false, isClosed: false);
            ctx.ArcTo(p1, new Size(radius, radius), 0, sweep > 180, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);
        }
        geo.Freeze();
        return geo;
    }

    static string CenterText(double? percent)
    {
        if (percent is null || double.IsNaN(percent.Value) || double.IsInfinity(percent.Value)) return "—";
        var value = percent.Value;
        var rounded = Math.Round(value, MidpointRounding.AwayFromZero);
        if (Math.Abs(value) >= 100 || Math.Abs(value - rounded) < 0.05)
            return rounded.ToString("0", CultureInfo.InvariantCulture);
        return value.ToString("0.0", CultureInfo.InvariantCulture);
    }

    static string PercentLabel(double? percent) =>
        percent is null ? "—" : CenterText(percent) + "%";

    static double? Add(double? a, double? b)
    {
        if (a is null || b is null) return null;
        return Math.Round(a.Value + b.Value, 2, MidpointRounding.AwayFromZero);
    }

    static double? PercentOf(double? used, double? limit)
    {
        if (used is null || limit is null || limit <= 0) return null;
        return Math.Round(used.Value / limit.Value * 1000, MidpointRounding.AwayFromZero) / 10.0;
    }

    static string Money(double? value)
    {
        if (value is null || double.IsNaN(value.Value) || double.IsInfinity(value.Value)) return "—";
        var cents = (long)Math.Round(value.Value * 100, MidpointRounding.AwayFromZero);
        var sign = cents < 0 ? "-" : "";
        var abs = Math.Abs(cents);
        var whole = abs / 100;
        var frac = abs % 100;
        return frac == 0 ? $"{sign}${whole}" : $"{sign}${whole}.{frac:00}";
    }

    static Brush BrushOf(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        if (brush.CanFreeze) brush.Freeze();
        return brush;
    }
}
