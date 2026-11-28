using System.Collections.Specialized;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace BiliNative.App.Controls;

/// <summary>
/// Virtualizing vertical stack for ItemsRepeater whose items differ in height, such as comments. Unlike
/// <see cref="StackLayout"/>, which places the items above the realized ones by an average that shifts with every
/// realized item, it keeps the height each item was measured at, so the list keeps the same length once its items
/// have been seen and a list scrolled to its end stays still.
/// </summary>
public sealed partial class MeasuredStackLayout : VirtualizingLayout
{
    /// <summary>Height assumed for an item that has not been measured yet, until some item has been.</summary>
    private const double DefaultEstimate = 120;

    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(MeasuredStackLayout), new PropertyMetadata(0d, OnLayoutPropertyChanged));

    /// <summary>Vertical distance between items.</summary>
    public double Spacing
    {
        get => (double)GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    private static void OnLayoutPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((MeasuredStackLayout)d).InvalidateMeasure();

    private sealed class State
    {
        /// <summary>Measured height per item; NaN for an item not measured at the current width.</summary>
        public readonly List<double> Heights = [];
        public readonly List<double> Tops = [];
        public int First = -1;
        public int Last = -1;
        public double Width = -1;
        public double KnownTotal;
        public int KnownCount;

        public double Estimate => KnownCount > 0 ? KnownTotal / KnownCount : DefaultEstimate;

        public double HeightAt(int index) => Heights[index] is var h && double.IsNaN(h) ? Estimate : h;

        public void SetHeight(int index, double height)
        {
            Forget(index);
            Heights[index] = height;
            KnownTotal += height;
            KnownCount++;
        }

        public void Forget(int index)
        {
            if (!double.IsNaN(Heights[index]))
            {
                KnownTotal -= Heights[index];
                KnownCount--;
                Heights[index] = double.NaN;
            }
        }

        public void ForgetAll()
        {
            for (var i = 0; i < Heights.Count; i++)
            {
                Heights[i] = double.NaN;
            }
            KnownTotal = 0;
            KnownCount = 0;
        }
    }

    protected override void InitializeForContextCore(VirtualizingLayoutContext context)
        => context.LayoutState = new State();

    protected override void UninitializeForContextCore(VirtualizingLayoutContext context)
        => context.LayoutState = null;

    protected override void OnItemsChangedCore(VirtualizingLayoutContext context, object source, NotifyCollectionChangedEventArgs args)
    {
        if (context.LayoutState is not State state)
        {
            return;
        }
        var appended = args.Action == NotifyCollectionChangedAction.Add && args.NewStartingIndex > state.Last;
        if (!appended)
        {
            RecycleRange(context, state.First, state.Last);
            state.First = state.Last = -1;
        }

        switch (args.Action)
        {
            case NotifyCollectionChangedAction.Add:
                state.Heights.InsertRange(args.NewStartingIndex, Enumerable.Repeat(double.NaN, args.NewItems!.Count));
                break;
            case NotifyCollectionChangedAction.Remove:
                RemoveHeights(state, args.OldStartingIndex, args.OldItems!.Count);
                break;
            case NotifyCollectionChangedAction.Replace:
                for (var i = 0; i < args.NewItems!.Count; i++)
                {
                    state.Forget(args.NewStartingIndex + i);
                }
                break;
            case NotifyCollectionChangedAction.Move:
                RemoveHeights(state, args.OldStartingIndex, args.OldItems!.Count);
                state.Heights.InsertRange(args.NewStartingIndex, Enumerable.Repeat(double.NaN, args.OldItems.Count));
                break;
            default:
                state.Heights.Clear();
                state.KnownTotal = 0;
                state.KnownCount = 0;
                break;
        }
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(VirtualizingLayoutContext context, Size availableSize)
    {
        var state = (State)context.LayoutState;
        var count = context.ItemCount;
        var width = double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width;
        SyncCount(state, count);
        if (count == 0 || width <= 0)
        {
            RecycleRange(context, state.First, state.Last);
            state.First = state.Last = -1;
            return new Size(width, 0);
        }
        if (width != state.Width)
        {
            // Text wraps differently at another width, so every height has to be measured again.
            state.ForgetAll();
            state.Width = width;
        }

        var rect = context.RealizationRect;
        var top = 0d;
        var first = 0;
        while (first < count - 1 && top + state.HeightAt(first) + Spacing <= rect.Y)
        {
            top += state.HeightAt(first) + Spacing;
            first++;
        }

        RecycleRange(context, state.First, Math.Min(state.Last, first - 1));
        state.Tops.Clear();
        var last = first;
        for (var i = first; i < count; i++)
        {
            var element = context.GetOrCreateElementAt(i);
            element.Measure(new Size(width, double.PositiveInfinity));
            state.SetHeight(i, element.DesiredSize.Height);
            state.Tops.Add(top);
            last = i;
            top += element.DesiredSize.Height + Spacing;
            if (top >= rect.Y + rect.Height)
            {
                break;
            }
        }
        RecycleRange(context, Math.Max(state.First, last + 1), state.Last);
        state.First = first;
        state.Last = last;

        for (var i = last + 1; i < count; i++)
        {
            top += state.HeightAt(i) + Spacing;
        }
        return new Size(width, Math.Max(0, top - Spacing));
    }

    protected override Size ArrangeOverride(VirtualizingLayoutContext context, Size finalSize)
    {
        var state = (State)context.LayoutState;
        for (var i = state.First; i >= 0 && i <= state.Last; i++)
        {
            context.GetOrCreateElementAt(i).Arrange(new Rect(0, state.Tops[i - state.First], finalSize.Width, state.Heights[i]));
        }
        return finalSize;
    }

    private static void SyncCount(State state, int count)
    {
        if (state.Heights.Count < count)
        {
            state.Heights.AddRange(Enumerable.Repeat(double.NaN, count - state.Heights.Count));
        }
        else if (state.Heights.Count > count)
        {
            RemoveHeights(state, count, state.Heights.Count - count);
        }
    }

    private static void RemoveHeights(State state, int index, int count)
    {
        for (var i = index; i < index + count; i++)
        {
            state.Forget(i);
        }
        state.Heights.RemoveRange(index, count);
    }

    private static void RecycleRange(VirtualizingLayoutContext context, int first, int last)
    {
        for (var i = first; i >= 0 && i <= last && i < context.ItemCount; i++)
        {
            context.RecycleElement(context.GetOrCreateElementAt(i));
        }
    }
}
