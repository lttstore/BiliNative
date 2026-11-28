using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;
using Windows.UI;

namespace BiliNative.App.Controls;

/// <summary>
/// Shared shimmer brush of the skeleton cards: one gradient spanning four element widths
/// (`background-size: 400%`) that slides across every skeleton block in 1.2s, driven by a single animation.
/// </summary>
internal static class SkeletonShimmer
{
    private static readonly GradientStop Base1 = new() { Offset = 0.25 };
    private static readonly GradientStop Highlight = new() { Offset = 0.45 };
    private static readonly GradientStop Base2 = new() { Offset = 0.65 };
    private static readonly TranslateTransform Slide = new() { X = -3 };
    private static Storyboard? _storyboard;

    public static LinearGradientBrush Brush { get; } = CreateBrush();

    private static LinearGradientBrush CreateBrush()
    {
        var brush = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.RelativeToBoundingBox,
            StartPoint = new Point(0, 0),
            EndPoint = new Point(4, 0),
            RelativeTransform = Slide,
        };
        brush.GradientStops.Add(Base1);
        brush.GradientStops.Add(Highlight);
        brush.GradientStops.Add(Base2);
        return brush;
    }

    /// <summary>Applies the theme colors (graph_bg_regular base, bg1 highlight).</summary>
    public static void UpdateTheme(FrameworkElement themeSource)
    {
        var baseColor = ((SolidColorBrush)ThemeBrushes.Get(themeSource, "GraphBgRegularBrush")).Color;
        var highlight = ((SolidColorBrush)ThemeBrushes.Get(themeSource, "Bg1Brush")).Color;
        Base1.Color = baseColor;
        Base2.Color = baseColor;
        Highlight.Color = highlight;
    }

    public static void Start()
    {
        if (_storyboard is not null)
        {
            return;
        }
        var animation = new DoubleAnimation
        {
            From = -3,
            To = 0,
            Duration = TimeSpan.FromSeconds(1.2),
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
            EnableDependentAnimation = true,
        };
        Storyboard.SetTarget(animation, Slide);
        Storyboard.SetTargetProperty(animation, "X");
        _storyboard = new Storyboard();
        _storyboard.Children.Add(animation);
        _storyboard.Begin();
    }

    public static void Stop()
    {
        _storyboard?.Stop();
        _storyboard = null;
    }
}
