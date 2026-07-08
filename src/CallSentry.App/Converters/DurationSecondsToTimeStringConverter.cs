using System.Globalization;
using System.Windows.Data;

namespace CallSentry.App.Converters;

/// <summary>Integer seconds -&gt; "mm:ss" display string.</summary>
public class DurationSecondsToTimeStringConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        int seconds = value switch
        {
            int i => i,
            long l => (int)l,
            double d => (int)d,
            _ => 0,
        };

        if (seconds < 0) seconds = 0;
        var span = TimeSpan.FromSeconds(seconds);
        return span.TotalHours >= 1
            ? $"{(int)span.TotalHours}:{span.Minutes:D2}:{span.Seconds:D2}"
            : $"{span.Minutes:D2}:{span.Seconds:D2}";
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
