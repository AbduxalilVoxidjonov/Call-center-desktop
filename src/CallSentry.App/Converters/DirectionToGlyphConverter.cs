using System.Globalization;
using System.Windows.Data;
using CallSentry.App.Models;

namespace CallSentry.App.Converters;

/// <summary>CallDirection -&gt; a short text glyph (no icon font dependency).</summary>
public class DirectionToGlyphConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is CallDirection dir && dir == CallDirection.Outbound ? "↑ Chiquvchi" : "↓ Kiruvchi";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
