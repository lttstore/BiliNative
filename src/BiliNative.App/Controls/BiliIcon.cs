using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BiliNative.App.Controls;

/// <summary>
/// Vector icon from Themes/Icons.xaml. The icon's currentColor follows <see cref="Control.Foreground"/>.
/// </summary>
public sealed partial class BiliIcon : ContentControl
{
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(
        nameof(Glyph), typeof(string), typeof(BiliIcon), new PropertyMetadata(null, OnGlyphChanged));

    public BiliIcon()
    {
        IsTabStop = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
    }

    /// <summary>Icon key without the "Icon." prefix, e.g. "SidebarHome".</summary>
    public string? Glyph
    {
        get => (string?)GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    private static void OnGlyphChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var icon = (BiliIcon)d;
        if (e.NewValue is string key
            && Application.Current.Resources.TryGetValue("Icon." + key, out var template)
            && template is ControlTemplate controlTemplate)
        {
            icon.Template = controlTemplate;
        }
        else
        {
            icon.Template = null;
        }
    }
}
