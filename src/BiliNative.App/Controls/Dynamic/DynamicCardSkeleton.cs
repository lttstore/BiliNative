using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;

namespace BiliNative.App.Controls.Dynamic;

/// <summary>Placeholder of a dynamic card while a page loads: 203 high, an avatar, the name and time bars and three text bars.</summary>
internal sealed partial class DynamicCardSkeleton : UserControl
{
    private const double CardHeight = 203;

    public DynamicCardSkeleton()
    {
        var author = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        author.Children.Add(new Ellipse { Width = 40, Height = 40, Fill = SkeletonShimmer.Brush });
        var names = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(Bar(100, 16));
        names.Children.Add(Bar(140, 12));
        author.Children.Add(names);

        var lines = new StackPanel { Spacing = 10, Margin = new Thickness(0, 20, 0, 0) };
        lines.Children.Add(Bar(double.NaN, 18));
        lines.Children.Add(Bar(double.NaN, 18));
        lines.Children.Add(Bar(240, 18));

        var stack = new StackPanel();
        stack.Children.Add(author);
        stack.Children.Add(lines);
        Content = new Border
        {
            Height = CardHeight,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(20),
            Child = stack,
        };
        ActualThemeChanged += (_, _) => UpdateBackground();
        Loaded += (_, _) => UpdateBackground();
    }

    private void UpdateBackground() => ((Border)Content).Background = ThemeBrushes.Get(this, "Bg1Brush");

    /// <param name="width">NaN for a bar across the whole card.</param>
    private static Border Bar(double width, double height) => new()
    {
        Width = width,
        Height = height,
        HorizontalAlignment = double.IsNaN(width) ? HorizontalAlignment.Stretch : HorizontalAlignment.Left,
        CornerRadius = new CornerRadius(4),
        Background = SkeletonShimmer.Brush,
    };
}
