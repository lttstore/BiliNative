using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace BiliNative.App.Controls;

/// <summary>Left-to-right panel that wraps its children onto new rows (`flex-wrap: wrap`).</summary>
public sealed partial class WrapPanel : Panel
{
    /// <summary>Gap after every item of a row.</summary>
    public double HorizontalSpacing { get; set; }

    /// <summary>Gap under every row.</summary>
    public double VerticalSpacing { get; set; }

    /// <summary>Height of all rows from the last measure, even when the panel is given less.</summary>
    public double ContentHeight { get; private set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = availableSize.Width;
        double x = 0, rowHeight = 0, height = 0, maxWidth = 0;
        foreach (var child in Children)
        {
            child.Measure(new Size(width, double.PositiveInfinity));
            var size = child.DesiredSize;
            if (x > 0 && x + size.Width > width)
            {
                height += rowHeight + VerticalSpacing;
                x = 0;
                rowHeight = 0;
            }
            x += size.Width + HorizontalSpacing;
            maxWidth = Math.Max(maxWidth, x);
            rowHeight = Math.Max(rowHeight, size.Height);
        }
        if (Children.Count > 0)
        {
            height += rowHeight + VerticalSpacing;
        }
        ContentHeight = height;
        return new Size(double.IsInfinity(width) ? maxWidth : width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double x = 0, y = 0, rowHeight = 0;
        foreach (var child in Children)
        {
            var size = child.DesiredSize;
            if (x > 0 && x + size.Width > finalSize.Width)
            {
                y += rowHeight + VerticalSpacing;
                x = 0;
                rowHeight = 0;
            }
            child.Arrange(new Rect(x, y, size.Width, size.Height));
            x += size.Width + HorizontalSpacing;
            rowHeight = Math.Max(rowHeight, size.Height);
        }
        return finalSize;
    }
}
