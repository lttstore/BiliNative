using System.Collections.ObjectModel;
using System.Collections.Specialized;
using BiliNative.App.Controls;
using BiliNative.App.Models;

namespace BiliNative.App.Pages.Home;

/// <summary>
/// Items of a card grid: loaded cards (<see cref="VideoCardItem"/>s and the other card data types) and
/// <see cref="SkeletonItem"/> placeholders.
/// Each mutation raises a single change notification.
/// </summary>
internal sealed class RecommendFeedCollection : ObservableCollection<object>
{
    public int SkeletonCount { get; private set; }

    public void ResetToSkeletons(int count)
    {
        Items.Clear();
        for (var i = 0; i < count; i++)
        {
            Items.Add(SkeletonItem.Instance);
        }
        SkeletonCount = count;
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    public void AppendSkeletons(int count)
    {
        var start = Items.Count;
        var added = new List<object>(count);
        for (var i = 0; i < count; i++)
        {
            Items.Add(SkeletonItem.Instance);
            added.Add(SkeletonItem.Instance);
        }
        SkeletonCount += count;
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, added, start));
    }

    /// <summary>
    /// Replaces the <paramref name="count"/> skeletons at <paramref name="start"/> with the loaded items.
    /// Reported as a reset so the grid re-realizes its pinned first element together with the rest.
    /// </summary>
    public void ResolveSkeletons(int start, int count, IReadOnlyList<object> loaded)
    {
        for (var i = 0; i < count; i++)
        {
            Items.RemoveAt(start);
        }
        for (var i = 0; i < loaded.Count; i++)
        {
            Items.Insert(start + i, loaded[i]);
        }
        SkeletonCount -= count;
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    /// <summary>Removes the loaded cards matching <paramref name="match"/>; skeletons stay in place.</summary>
    public void RemoveCards(Predicate<VideoCardItem> match)
    {
        var removed = false;
        for (var i = Items.Count - 1; i >= 0; i--)
        {
            if (Items[i] is VideoCardItem item && match(item))
            {
                Items.RemoveAt(i);
                removed = true;
            }
        }
        if (removed)
        {
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }

    public void RemoveSkeletons(int start, int count)
    {
        if (count <= 0)
        {
            return;
        }
        var removed = new List<object>(count);
        for (var i = 0; i < count; i++)
        {
            removed.Add(Items[start + i]);
        }
        for (var i = 0; i < count; i++)
        {
            Items.RemoveAt(start);
        }
        SkeletonCount -= count;
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Remove, removed, start));
    }
}
