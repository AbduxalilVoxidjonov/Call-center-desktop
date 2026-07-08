using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace CallSentry.App.Converters;

/// <summary>
/// Maps AppState.OverallHealth strings ("Green"/"Yellow"/"Red"/"Gray") to the current theme's
/// semantic brushes. Resolved by key lookup at convert-time (not cached) so it stays
/// theme-reactive across runtime Light/Dark swaps.
/// </summary>
public class HealthToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var key = (value as string) switch
        {
            "Green" => "BrushGood",
            "Yellow" => "BrushWarn",
            "Red" => "BrushError",
            _ => "BrushTextSecondary",
        };

        return Application.Current?.Resources[key] as Brush ?? Brushes.Gray;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
