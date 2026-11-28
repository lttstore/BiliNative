using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace BiliNative.App.Controls;

/// <summary>
/// Lays children out left to right, wrapping into rows. With <see cref="MaxRows"/> set, children past that row are
/// not shown and <see cref="HasOverflow"/> reports it.
/// </summary>
internal sealed partial class FlowPanel : Panel
{
    private double _horizontalSpacing;
    private double _verticalSpacing;
    private int _maxRows;

    public double HorizontalSpacing
    {
        get => _horizontalSpacing;
        set
        {
            _horizontalSpacing = value;
            InvalidateMeasure();
        }
    }

    public double VerticalSpacing
    {
        get => _verticalSpacing;
        set
        {
            _verticalSpacing = value;
            InvalidateMeasure();
        }
    }

    /// <summary>Maximum number of rows shown; 0 shows every row.</summary>
    public int MaxRows
    {
        get => _maxRows;
        set
        {
            _maxRows = Math.Max(0, value);
            InvalidateMeasure();
        }
    }

    /// <summary>True when the last measure had more rows than <see cref="MaxRows"/>.</summary>
    public bool HasOverflow { get; private set; }

    /// <summary>Raised after a measure changed <see cref="HasOverflow"/>.</summary>
    public event Action<FlowPanel>? OverflowChanged;

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? double.MaxValue : availableSize.Width;
        var overflow = false;
        var height = Layout(width, (child, _) => { }, measure: true, ref overflow);

        if (overflow != HasOverflow)
        {
            HasOverflow = overflow;
            DispatcherQueue.TryEnqueue(() => OverflowChanged?.Invoke(this));
        }
        return new Size(double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var overflow = false;
        Layout(finalSize.Width, (child, rect) => child.Arrange(rect), measure: false, ref overflow);
        return finalSize;
    }

    private double Layout(double width, Action<UIElement, Rect> place, bool measure, ref bool overflow)
    {
        double x = 0, y = 0, rowHeight = 0, bottom = 0;
        var row = 0;
        foreach (var child in Children)
        {
            if (measure)
            {
                child.Measure(new Size(width, double.PositiveInfinity));
            }
            var size = child.DesiredSize;
            if (x > 0 && x + size.Width > width)
            {
                row++;
                y += rowHeight + VerticalSpacing;
                x = 0;
                rowHeight = 0;
            }
            if (MaxRows > 0 && row >= MaxRows)
            {
                overflow = true;
                place(child, new Rect(0, 0, 0, 0));
                continue;
            }
            place(child, new Rect(x, y, size.Width, size.Height));
            x += size.Width + HorizontalSpacing;
            rowHeight = Math.Max(rowHeight, size.Height);
            bottom = y + rowHeight;
        }
        return bottom;
    }
}
