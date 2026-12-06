using System.Collections.Specialized;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace BiliNative.App.Controls;

/// <summary>
/// Virtualizing uniform grid for ItemsRepeater, equivalent to the client's `.row.gutter_* > .col_*` grid:
/// fixed column count, columns flush with both edges, items sized from the first item's measured height.
/// </summary>
public sealed partial class BiliGridLayout : VirtualizingLayout
{
    public static readonly DependencyProperty ColumnsProperty = DependencyProperty.Register(
        nameof(Columns), typeof(int), typeof(BiliGridLayout), new PropertyMetadata(4, OnLayoutPropertyChanged));

    public static readonly DependencyProperty ColumnSpacingProperty = DependencyProperty.Register(
        nameof(ColumnSpacing), typeof(double), typeof(BiliGridLayout), new PropertyMetadata(20d, OnLayoutPropertyChanged));

    public static readonly DependencyProperty RowSpacingProperty = DependencyProperty.Register(
        nameof(RowSpacing), typeof(double), typeof(BiliGridLayout), new PropertyMetadata(40d, OnLayoutPropertyChanged));

    /// <summary>Column count; pages update it from <see cref="Breakpoints"/> when the window width changes.</summary>
    public int Columns
    {
        get => (int)GetValue(ColumnsProperty);
        set => SetValue(ColumnsProperty, value);
    }

    /// <summary>Horizontal gutter between columns (gutter_md = 20, gutter_sm = 12, default row = 16).</summary>
    public double ColumnSpacing
    {
        get => (double)GetValue(ColumnSpacingProperty);
        set => SetValue(ColumnSpacingProperty, value);
    }

    /// <summary>Vertical distance between rows (the card's bottom margin in the client).</summary>
    public double RowSpacing
    {
        get => (double)GetValue(RowSpacingProperty);
        set => SetValue(RowSpacingProperty, value);
    }

    private static void OnLayoutPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((BiliGridLayout)d).InvalidateMeasure();

    private sealed class State
    {
        public int First = -1;
        public int Last = -1;
        public double ItemWidth;
        public double ItemHeight = -1;
        public double MeasuredWidth = -1;
    }

    protected override void InitializeForContextCore(VirtualizingLayoutContext context)
        => context.LayoutState = new State();

    protected override void UninitializeForContextCore(VirtualizingLayoutContext context)
        => context.LayoutState = null;

    protected override void OnItemsChangedCore(VirtualizingLayoutContext context, object source, NotifyCollectionChangedEventArgs args)
    {
        if (context.LayoutState is State state && !KeepRealizedElements(context, state, args))
        {
            RecycleRange(context, state, state.First, state.Last);
            state.First = state.Last = -1;
            state.ItemHeight = -1;
        }
        InvalidateMeasure();
    }

    /// <summary>
    /// Follows a change after the first item without recycling the elements before it, so the cards on screen keep
    /// their covers while the items after them change (skeletons resolving into a loaded page). Before this runs, the
    /// repeater has moved the indices of the elements after an added or removed range and cleared the elements of
    /// removed items; it leaves the elements of replaced items realized with their old data, so those are recycled here.
    /// False when everything is realized again: a reset, a move, a change of the first item, whose height sizes every
    /// item, or a replacement by a different number of items.
    /// </summary>
    private static bool KeepRealizedElements(VirtualizingLayoutContext context, State state, NotifyCollectionChangedEventArgs args)
    {
        switch (args.Action)
        {
            case NotifyCollectionChangedAction.Add when args.NewStartingIndex > 0:
            {
                var index = args.NewStartingIndex;
                var count = args.NewItems!.Count;
                if (index <= state.Last)
                {
                    if (index <= state.First)
                    {
                        state.First += count;
                    }
                    state.Last += count;
                }
                return true;
            }
            case NotifyCollectionChangedAction.Remove when args.OldStartingIndex > 0:
            {
                var index = args.OldStartingIndex;
                var count = args.OldItems!.Count;
                if (index <= state.Last)
                {
                    state.First = index + count <= state.First ? state.First - count : Math.Min(state.First, index);
                    state.Last = Math.Max(state.Last - count, index - 1);
                    if (state.Last < state.First)
                    {
                        state.First = state.Last = -1;
                    }
                }
                return true;
            }
            case NotifyCollectionChangedAction.Replace
                when args.NewStartingIndex > 0 && args.NewItems!.Count == args.OldItems!.Count:
            {
                var index = args.NewStartingIndex;
                RecycleRange(context, state, Math.Max(index, state.First), Math.Min(state.Last, index + args.NewItems.Count - 1));
                return true;
            }
            default:
                return false;
        }
    }

    protected override Size MeasureOverride(VirtualizingLayoutContext context, Size availableSize)
    {
        var state = (State)context.LayoutState;
        var count = context.ItemCount;
        var columns = Math.Max(1, Columns);
        var width = double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width;
        if (count == 0 || width <= 0)
        {
            RecycleRange(context, state, state.First, state.Last);
            state.First = state.Last = -1;
            return new Size(width, 0);
        }

        state.ItemWidth = Math.Max(0, (width - (columns - 1) * ColumnSpacing) / columns);

        // Item height is uniform: probe item 0 at the column width whenever the width or the items changed.
        var probe = default(UIElement);
        var probeWasRealized = state.First <= 0 && state.Last >= 0;
        if (state.ItemHeight < 0 || state.MeasuredWidth != state.ItemWidth)
        {
            probe = context.GetOrCreateElementAt(0);
            probe.Measure(new Size(state.ItemWidth, double.PositiveInfinity));
            state.ItemHeight = probe.DesiredSize.Height;
            state.MeasuredWidth = state.ItemWidth;
        }
        var rowPitch = state.ItemHeight + RowSpacing;

        var rows = (count + columns - 1) / columns;
        var totalHeight = rows * state.ItemHeight + (rows - 1) * RowSpacing;

        var rect = context.RealizationRect;
        var firstRow = rowPitch > 0 ? Math.Max(0, (int)Math.Floor(rect.Y / rowPitch)) : 0;
        var lastRow = rowPitch > 0 ? Math.Min(rows - 1, (int)Math.Floor((rect.Y + rect.Height) / rowPitch)) : rows - 1;
        var newFirst = Math.Min(count - 1, firstRow * columns);
        var newLast = lastRow < firstRow ? newFirst - 1 : Math.Min(count - 1, (lastRow + 1) * columns - 1);

        // Recycle elements that left the realization window.
        for (var i = state.First; i >= 0 && i <= state.Last; i++)
        {
            if (i < newFirst || i > newLast)
            {
                context.RecycleElement(context.GetOrCreateElementAt(i));
            }
        }

        for (var i = newFirst; i <= newLast; i++)
        {
            var element = context.GetOrCreateElementAt(i);
            element.Measure(new Size(state.ItemWidth, state.ItemHeight));
        }
        if (probe is not null && !probeWasRealized && (newFirst > 0 || newLast < 0))
        {
            context.RecycleElement(probe);
        }
        state.First = newFirst;
        state.Last = newLast;

        return new Size(width, totalHeight);
    }

    protected override Size ArrangeOverride(VirtualizingLayoutContext context, Size finalSize)
    {
        var state = (State)context.LayoutState;
        var columns = Math.Max(1, Columns);
        var rowPitch = state.ItemHeight + RowSpacing;

        void Place(int index)
        {
            var element = context.GetOrCreateElementAt(index);
            var row = index / columns;
            var column = index % columns;
            element.Arrange(new Rect(
                column * (state.ItemWidth + ColumnSpacing),
                row * rowPitch,
                state.ItemWidth,
                state.ItemHeight));
        }

        for (var i = state.First; i >= 0 && i <= state.Last; i++)
        {
            Place(i);
        }
        return finalSize;
    }

    private static void RecycleRange(VirtualizingLayoutContext context, State state, int first, int last)
    {
        for (var i = first; i >= 0 && i <= last && i < context.ItemCount; i++)
        {
            context.RecycleElement(context.GetOrCreateElementAt(i));
        }
    }
}
