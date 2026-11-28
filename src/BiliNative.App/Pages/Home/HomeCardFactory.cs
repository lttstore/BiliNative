using BiliNative.App.Controls;
using BiliNative.App.Models;
using BiliNative.App.Player;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BiliNative.App.Pages.Home;

/// <summary>
/// Element factory of the home 直播 / 热门 / 追番 / 影视 grids: pools <see cref="HotVideoCard"/>s, <see cref="MediaCard"/>s
/// and skeletons. Videos open in the player; live rooms and seasons open their web page in the browser.
/// </summary>
internal sealed class HomeCardFactory : IElementFactory
{
    private readonly Stack<HotVideoCard> _videoCards = new();
    private readonly Stack<MediaCard> _mediaCards = new();
    private readonly Stack<VideoCardSkeleton> _videoSkeletons = new();
    private readonly Dictionary<MediaCardShape, Stack<MediaCardSkeleton>> _mediaSkeletons = [];

    /// <summary>Shape of the skeletons; null for video skeletons.</summary>
    public MediaCardShape? SkeletonShape { get; set; }

    public UIElement GetElement(ElementFactoryGetArgs args)
    {
        switch (args.Data)
        {
            case HotVideoItem video:
                if (!_videoCards.TryPop(out var videoCard))
                {
                    videoCard = new HotVideoCard();
                    videoCard.Invoked += OpenVideo;
                }
                videoCard.Bind(video);
                return videoCard;
            case MediaCardItem media:
                if (!_mediaCards.TryPop(out var mediaCard))
                {
                    mediaCard = new MediaCard();
                    mediaCard.Invoked += OpenLink;
                }
                mediaCard.Bind(media);
                return mediaCard;
        }

        if (SkeletonShape is not { } shape)
        {
            return _videoSkeletons.TryPop(out var skeleton) ? skeleton : new VideoCardSkeleton();
        }
        return _mediaSkeletons.TryGetValue(shape, out var pool) && pool.TryPop(out var mediaSkeleton)
            ? mediaSkeleton
            : new MediaCardSkeleton(shape);
    }

    public void RecycleElement(ElementFactoryRecycleArgs args)
    {
        switch (args.Element)
        {
            case HotVideoCard card:
                card.Unbind();
                _videoCards.Push(card);
                break;
            case MediaCard card:
                card.Unbind();
                _mediaCards.Push(card);
                break;
            case VideoCardSkeleton skeleton:
                _videoSkeletons.Push(skeleton);
                break;
            case MediaCardSkeleton skeleton:
                if (!_mediaSkeletons.TryGetValue(skeleton.Shape, out var pool))
                {
                    _mediaSkeletons[skeleton.Shape] = pool = new Stack<MediaCardSkeleton>();
                }
                pool.Push(skeleton);
                break;
        }
    }

    private static void OpenVideo(VideoCardItem item)
        => PlayerWindowManager.Open(new PlayerLaunchRequest(item.Bvid, item.Cid, item.Title, item.CoverUrl));

    // The player plays UGC videos only, so live rooms and seasons open on the website.
    private static async void OpenLink(MediaCardItem item)
        => await Windows.System.Launcher.LaunchUriAsync(item.Link);
}
