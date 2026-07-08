using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace CallSentry.App.Converters;

/// <summary>int count == 0 -&gt; Visible (used for "list is empty" placeholder text), otherwise Collapsed.</summary>
public class ZeroCountToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => (value is int count && count == 0) ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
