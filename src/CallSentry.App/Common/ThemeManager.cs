using System.Windows;
using CallSentry.App.Models;
using Microsoft.Win32;

namespace CallSentry.App.Common;

/// <summary>
/// Applies the Light/Dark color ResourceDictionary at runtime by swapping whichever
/// "Colors.*.xaml" dictionary is currently merged into Application.Current.Resources.
/// Themes/Styles.xaml (which references the brush keys via DynamicResource) is merged
/// once at startup by the integrator and is never touched here.
/// </summary>
public static class ThemeManager
{
    public static event Action? ThemeChanged;

    public static void ApplyTheme(ThemeMode mode)
    {
        var resolved = mode == ThemeMode.System ? ResolveSystemTheme() : mode;
        var uriPath = resolved == ThemeMode.Dark ? "Themes/Colors.Dark.xaml" : "Themes/Colors.Light.xaml";

        var app = Application.Current;
        if (app == null) return;

        var newDictionary = new ResourceDictionary { Source = new Uri(uriPath, UriKind.Relative) };

        var merged = app.Resources.MergedDictionaries;
        for (int i = merged.Count - 1; i >= 0; i--)
        {
            var source = merged[i].Source;
            if (source != null && source.OriginalString.Contains("Colors."))
            {
                merged.RemoveAt(i);
            }
        }

        merged.Add(newDictionary);

        ThemeChanged?.Invoke();
    }

    private static ThemeMode ResolveSystemTheme()
    {
        try
        {
            var value = Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme",
                null);

            if (value is int intValue)
            {
                return intValue == 0 ? ThemeMode.Dark : ThemeMode.Light;
            }
        }
        catch
        {
            // Fall through to default below — registry key missing or inaccessible.
        }

        return ThemeMode.Light;
    }
}
