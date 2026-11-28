using BiliNative.App.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace BiliNative.App.Controls;

/// <summary>Placeholder of a <see cref="MediaCard"/> while its data loads: cover, title bar and subtitle bar.</summary>
internal sealed partial class MediaCardSkeleton : UserControl
{
    private readonly Canvas _canvas = new();
    private readonly Border _cover = Block(6);
    private readonly Border _title = Block(4);
    private readonly Border _sub = Block(4);

    public MediaCardSkeleton(MediaCardShape shape)
    {
        Shape = shape;
        _canvas.Children.Add(_cover);
        _canvas.Children.Add(_title);
        _canvas.Children.Add(_sub);
        Content = _canvas;
    }

    public MediaCardShape Shape { get; }

    private static Border Block(double radius) => new()
    {
        CornerRadius = new CornerRadius(radius),
        Background = SkeletonShimmer.Brush,
    };

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width;
        var coverHeight = MediaCard.CoverHeight(Shape, width);
        var top = coverHeight + MediaCard.InfoMarginTop(Shape);

        Place(_cover, 0, 0, width, coverHeight);
        Place(_title, 0, top + 2, width * 0.72, 18);
        Place(_sub, 0, top + 22 + 4, width * 0.5, 16);

        var height = MediaCard.MeasureHeight(Shape, width);
        _canvas.Width = width;
        _canvas.Height = height;
        _canvas.Measure(new Size(width, height));
        return new Size(width, height);
    }

    private static void Place(Border block, double left, double top, double width, double height)
    {
        Canvas.SetLeft(block, left);
        Canvas.SetTop(block, top);
        block.Width = width;
        block.Height = height;
    }
}
