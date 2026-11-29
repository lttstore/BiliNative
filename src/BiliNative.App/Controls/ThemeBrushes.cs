using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace BiliNative.App.Controls;

/// <summary>
/// Resolves brushes from Themes/Colors.xaml for the element's actual theme (for code-driven visuals), falling back to
/// the brushes shared by both themes.
/// </summary>
internal static class ThemeBrushes
{
    public static Brush Get(FrameworkElement element, string key)
    {
        var theme = element.ActualTheme == ElementTheme.Dark ? "Dark" : "Light";
        var resources = Application.Current.Resources;
        if (FindThemed(resources, theme, key) is Brush brush)
        {
            return brush;
        }
        // Brushes shared by both themes are declared outside the theme dictionaries. This lookup must come last:
        // a plain lookup also searches theme dictionaries, but for the application's theme, not the element's.
        if (resources.TryGetValue(key, out var shared) && shared is Brush sharedBrush)
        {
            return sharedBrush;
        }
        throw new KeyNotFoundException($"Theme brush '{key}' not found.");
    }

    /// <summary>
    /// Calls <paramref name="apply"/> whenever <paramref name="element"/>'s actual theme changes, for visuals that
    /// code resolves with <see cref="Get"/>. A plain ActualThemeChanged handler is not enough: once an element has
    /// left the live tree (a cached page navigated away from, header content swapped out, a recycled card), WinUI no
    /// longer raises the event to the handlers it already had. The handler is therefore registered again on every
    /// Loaded, and a theme switch made while the element was out of the tree is applied when it returns.
    /// </summary>
    public static void Track(FrameworkElement element, Action apply)
    {
        ElementTheme? applied = null;

        void OnThemeChanged(FrameworkElement sender, object args)
        {
            applied = element.ActualTheme;
            apply();
        }

        element.ActualThemeChanged += OnThemeChanged;
        element.Loaded += (_, _) =>
        {
            element.ActualThemeChanged -= OnThemeChanged;
            element.ActualThemeChanged += OnThemeChanged;
            var theme = element.ActualTheme;
            var missed = applied is { } last && last != theme;
            applied = theme;
            if (missed)
            {
                apply();
            }
        };
    }

    /// <summary>Colour of a solid theme brush, for colour transitions on element-owned brushes.</summary>
    public static Windows.UI.Color GetColor(FrameworkElement element, string key) => ((SolidColorBrush)Get(element, key)).Color;

    private static object? FindThemed(ResourceDictionary dictionary, string theme, string key)
    {
        if (dictionary.ThemeDictionaries.TryGetValue(theme, out var themed)
            && ((ResourceDictionary)themed).TryGetValue(key, out var value))
        {
            return value;
        }
        foreach (var merged in dictionary.MergedDictionaries)
        {
            if (FindThemed(merged, theme, key) is { } found)
            {
                return found;
            }
        }
        return null;
    }
}
