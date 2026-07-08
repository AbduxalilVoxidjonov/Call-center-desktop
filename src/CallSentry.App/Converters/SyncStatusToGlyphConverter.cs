using System.Globalization;
using System.Windows.Data;
using CallSentry.App.Models;

namespace CallSentry.App.Converters;

/// <summary>SyncStatus -&gt; a short text glyph: Pending "⏳", Synced "✓", Failed "✗".</summary>
public class SyncStatusToGlyphConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value switch
        {
            SyncStatus.Synced => "✓",
            SyncStatus.Failed => "✗",
            _ => "⏳",
        };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
