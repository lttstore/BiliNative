using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace BiliNative.App.Controls.Dynamic;

/// <summary>
/// Picture layout of a dynamic: one picture in a box of its own proportions, two or four in two columns and any
/// other count in three columns of square tiles (the nine-grid), all sized from the available width.
/// </summary>
internal sealed partial class DynamicPictureGrid : Panel
{
    public const double Gap = 4;

    /// <summary>Width share a single landscape picture takes; portrait pictures take less.</summary>
    private const double SingleWidthShare = 0.72;
    private const double SingleMaxHeight = 400;

    private double _tile;
    private Size _single;

    /// <summary>Height / width of the box of a single picture.</summary>
    public double SingleAspect { get; set; } = 1;

    private int Columns => Children.Count switch
    {
        1 => 1,
        2 or 4 => 2,
        _ => 3,
    };

    /// <summary>Side of a tile for <paramref name="width"/> of room; the tiles keep the three-column size in every layout.</summary>
    public static double TileSize(double width) => Math.Floor((width - 2 * Gap) / 3);

    /// <summary>Box of a single picture for <paramref name="width"/> of room.</summary>
    public static Size SingleSize(double width, double aspect)
    {
        var boxWidth = width * SingleWidthShare;
        var boxHeight = boxWidth * aspect;
        if (boxHeight > SingleMaxHeight)
        {
            boxHeight = SingleMaxHeight;
            boxWidth = boxHeight / aspect;
        }
        return new Size(Math.Floor(boxWidth), Math.Floor(boxHeight));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width;
        if (Children.Count == 0 || width <= 0)
        {
            return new Size(0, 0);
        }
        if (Children.Count == 1)
        {
            var single = _single = SingleSize(width, SingleAspect);
            Children[0].Measure(single);
            return single;
        }
        var tile = _tile = TileSize(width);
        foreach (var child in Children)
        {
            child.Measure(new Size(tile, tile));
        }
        var columns = Columns;
        var rows = (Children.Count + columns - 1) / columns;
        return new Size(columns * tile + (columns - 1) * Gap, rows * tile + (rows - 1) * Gap);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count == 1)
        {
            Children[0].Arrange(new Rect(new Point(0, 0), _single));
            return finalSize;
        }
        var tile = _tile;
        var columns = Columns;
        for (var i = 0; i < Children.Count; i++)
        {
            var x = i % columns * (tile + Gap);
            var y = i / columns * (tile + Gap);
            Children[i].Arrange(new Rect(x, y, tile, tile));
        }
        return finalSize;
    }
}
