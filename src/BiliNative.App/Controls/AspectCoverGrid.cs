using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace BiliNative.App.Controls;

/// <summary>Grid whose height is always 9/16 of its width (the client's 16:9 `aspect-ratio` cover box).</summary>
public sealed partial class AspectCoverGrid : Grid
{
    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width;
        var size = new Size(width, Math.Round(width * 9 / 16, 1));
        foreach (var child in Children)
        {
            child.Measure(size);
        }
        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var size = new Size(finalSize.Width, Math.Round(finalSize.Width * 9 / 16, 1));
        foreach (var child in Children)
        {
            child.Arrange(new Rect(0, 0, size.Width, size.Height));
        }
        return size;
    }
}
