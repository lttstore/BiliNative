using BiliNative.Network.Models;

namespace BiliNative.App.Controls.Dynamic;

/// <summary>
/// A dynamic in a <see cref="DynamicFeedView"/> with the state the cards change, kept here so a recycled card shows it
/// again: the expanded text and the account's like.
/// </summary>
internal sealed class DynamicEntry(DynamicItem item)
{
    public DynamicItem Item { get; } = item;

    /// <summary>Whether the folded text of the dynamic (and of its forwarded original) is expanded.</summary>
    public bool IsExpanded { get; set; }

    public bool IsOriginalExpanded { get; set; }

    public bool IsLiked { get; set; } = item.Stat.IsLiked;

    public long LikeCount { get; set; } = item.Stat.Like;

    /// <summary>A like request is running; further clicks wait for it.</summary>
    public bool IsLikePending { get; set; }
}
