using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace WinTune.Infrastructure;

/// <summary>
/// Converts a bool to <see cref="Visibility"/> so state flags such as IsBusy can drive visibility.
/// Pass <c>invert</c> as the converter parameter to flip the result, which is how "show this only
/// when the list is empty" bindings are expressed.
/// The inverse direction is supported so a single instance can serve two-way bindings.
/// </summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var flag = value is true;
        if (IsInverted(parameter)) flag = !flag;
        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var result = value is Visibility.Visible;
        return IsInverted(parameter) ? !result : result;
    }

    private static bool IsInverted(object? parameter) =>
        parameter is string s && s.Equals("invert", StringComparison.OrdinalIgnoreCase);
}