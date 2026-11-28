using BiliNative.App.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BiliNative.App.Controls;

/// <summary>Marks a feed slot whose data is still loading; realized as a <see cref="VideoCardSkeleton"/>.</summary>
internal sealed class SkeletonItem
{
    public static SkeletonItem Instance { get; } = new();

    private SkeletonItem()
    {
    }
}

/// <summary>Element factory for ItemsRepeater that pools video cards and skeleton cards separately.</summary>
internal sealed class VideoCardFactory : IElementFactory
{
    private readonly Stack<VideoCard> _cards = new();
    private readonly Stack<VideoCardSkeleton> _skeletons = new();
    private readonly Action<VideoCardItem> _invoked;
    private readonly Action<VideoCardItem, bool> _dismissed;

    private readonly Func<VideoCardItem, IReadOnlyList<BiliMenuItem>>? _menuItems;
    private readonly bool _showWatchLater;

    /// <param name="menuItems">Replaces the feed menu of every card when given.</param>
    /// <param name="showWatchLater">False hides the watch-later button of every card.</param>
    public VideoCardFactory(
        Action<VideoCardItem> invoked,
        Action<VideoCardItem, bool> dismissed,
        Func<VideoCardItem, IReadOnlyList<BiliMenuItem>>? menuItems = null,
        bool showWatchLater = true)
    {
        _menuItems = menuItems;
        _showWatchLater = showWatchLater;
        _invoked = invoked;
        _dismissed = dismissed;
    }

    public UIElement GetElement(ElementFactoryGetArgs args)
    {
        if (args.Data is VideoCardItem item)
        {
            if (!_cards.TryPop(out var card))
            {
                card = new VideoCard { MenuItems = _menuItems, ShowWatchLaterButton = _showWatchLater };
                card.Invoked += _invoked;
                card.Dismissed += _dismissed;
            }
            card.Bind(item);
            return card;
        }
        return _skeletons.TryPop(out var skeleton) ? skeleton : new VideoCardSkeleton();
    }

    public void RecycleElement(ElementFactoryRecycleArgs args)
    {
        switch (args.Element)
        {
            case VideoCard card:
                card.Unbind();
                _cards.Push(card);
                break;
            case VideoCardSkeleton skeleton:
                _skeletons.Push(skeleton);
                break;
        }
    }
}
