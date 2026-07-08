using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace CallSentry.App.Converters;

/// <summary>Non-null/non-whitespace string -&gt; Visible, otherwise Collapsed. Used for error messages.</summary>
public class StringNotEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => string.IsNullOrWhiteSpace(value as string) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
