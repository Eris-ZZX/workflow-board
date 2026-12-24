using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace WorkflowBoard;

/// <summary>非空字符串 → Visible。用于 stale 提示。</summary>
public sealed class InverseEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => string.IsNullOrWhiteSpace(value as string) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
