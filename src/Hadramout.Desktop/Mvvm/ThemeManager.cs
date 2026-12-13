using System.Windows;

namespace Hadramout.Desktop.Mvvm;

/// <summary>
/// Switches Window resource dictionaries cleanly between approved GlossyBlue (light) and GlossyDark (night) themes.
/// </summary>
public static class ThemeManager
{
    private const string LightThemeUri = "Themes/GlossyBlue.xaml";
    private const string DarkThemeUri = "Themes/GlossyDark.xaml";

    public static void ApplyTheme(Window window, bool useDarkTheme)
    {
        ArgumentNullException.ThrowIfNull(window);

        string targetUri = useDarkTheme ? DarkThemeUri : LightThemeUri;
        var merged = window.Resources.MergedDictionaries;
        // Resolve the replacement first: a missing resource must not destroy the active theme.
        var replacement = new ResourceDictionary { Source = new Uri(targetUri, UriKind.Relative) };

        for (int i = merged.Count - 1; i >= 0; i--)
        {
            string? src = merged[i].Source?.OriginalString;
            if (src is not null &&
                (src.EndsWith(LightThemeUri, StringComparison.OrdinalIgnoreCase) ||
                 src.EndsWith(DarkThemeUri, StringComparison.OrdinalIgnoreCase)))
            {
                merged.RemoveAt(i);
            }
        }

        merged.Insert(0, replacement);
    }
}
