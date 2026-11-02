using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace WorkflowBoard;

/// <summary>
/// 字符串为空 / 空白 → Visible，否则 Collapsed。
/// 用于搜索框的占位提示（WPF 没有内置 placeholder，靠同层 TextBlock 叠出来）。
/// </summary>
public sealed class EmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => string.IsNullOrWhiteSpace(value as string) ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
