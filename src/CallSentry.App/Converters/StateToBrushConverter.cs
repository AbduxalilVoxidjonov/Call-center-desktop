using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace CallSentry.App.Converters;

/// <summary>
/// Generic status-dot colorizer for the Dashboard's status cards: matches the bound enum's
/// ToString() (ConnectionState, SipRegistrationState, ServiceRunState all work) against
/// known "good"/"warn"/"bad" state names and resolves the corresponding theme brush by key
/// lookup at convert-time, so it stays theme-reactive across runtime Light/Dark swaps.
/// </summary>
public class StateToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var name = value?.ToString() ?? "";
        var key = name switch
        {
            "Connected" or "Registered" or "Running" => "BrushGood",
            "Connecting" or "Registering" or "Starting" or "Stopping" => "BrushWarn",
            "Disconnected" or "Unregistered" or "Failed" or "Error" or "Stopped" => "BrushError",
            _ => "BrushTextSecondary",
        };

        return Application.Current?.Resources[key] as Brush ?? Brushes.Gray;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
