using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace CallSentry.App.Converters;

/// <summary>True -&gt; Collapsed, False -&gt; Visible (inverse of BoolToVisibilityConverter).</summary>
public class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => (value is bool b && b) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is Visibility v && v != Visibility.Visible;
}
