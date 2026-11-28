using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace BiliNative.App.Controls;

/// <summary>Placeholder card shown while feed items load (`bili-video-card__skeleton`).</summary>
internal sealed partial class VideoCardSkeleton : UserControl
{
    private readonly Canvas _canvas = new();
    private readonly Border _cover = Block(6);
    private readonly Border _title1 = Block(4);
    private readonly Border _title2 = Block(4);
    private readonly Border _sub = Block(4);

    public VideoCardSkeleton()
    {
        _canvas.Children.Add(_cover);
        _canvas.Children.Add(_title1);
        _canvas.Children.Add(_title2);
        _canvas.Children.Add(_sub);
        Content = _canvas;
    }

    private static Border Block(double radius) => new()
    {
        CornerRadius = new CornerRadius(radius),
        Background = SkeletonShimmer.Brush,
    };

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width;
        var m = VideoCardMetrics.For(XamlRoot?.Size.Width ?? 1707);
        var coverHeight = width * 9 / 16;
        var titleBar = m.TitleLineHeight - 4;
        var top = coverHeight + m.InfoMarginTop;

        Place(_cover, 0, 0, width, coverHeight);
        Place(_title1, 0, top, width * 0.94, titleBar);
        Place(_title2, 0, top + m.TitleLineHeight, width * 0.72, titleBar);
        Place(_sub, 0, top + m.TitleBlockHeight + 8, width * 0.5, m.SubLineHeight);

        var height = top + m.TitleBlockHeight + VideoCardMetrics.BottomRowMarginTop + m.SubLineHeight;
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
