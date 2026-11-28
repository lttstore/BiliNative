using BiliNative.App.Models;
using BiliNative.App.Services;
using BiliNative.Network.Media;
using BiliNative.Network.Models;
using VideoCardControl = BiliNative.App.Controls.VideoCard;
using VideoCardData = BiliNative.Network.Models.VideoCard;

namespace BiliNative.App.Pages.Home;

/// <summary>Card data of the home 直播 / 热门 / 追番 / 影视 grids.</summary>
internal static class HomeCards
{
    // Horizontal covers top out at 344 DIP wide and posters at 226; these keep them sharp up to ~200% scaling.
    private const int WideCoverWidth = 672;
    private const int WideCoverHeight = 378;
    private const int PosterWidth = 450;
    private const int PosterHeight = 600;
    private const string ScoreColor = "#FFB112";

    public static HotVideoItem Video(VideoCardData card, int rank = 0, string? note = null, HotNoteStyle noteStyle = HotNoteStyle.Reason)
        => new(LiveRecommendFeedSource.ToItem(card), rank, note, noteStyle);

    public static MediaCardItem Live(LiveRoom room) => new(
        MediaCardShape.Live,
        room.Title,
        BiliImageUrl.Resize(room.CoverUrl, WideCoverWidth, WideCoverHeight, BiliImageFormat.Jpeg),
        room.AnchorName,
        new Uri(room.Url),
        StatsLeft: VideoCardControl.FormatCount(room.Online),
        StatsRight: room.AreaName);

    public static MediaCardItem Season(PgcCard card, MediaCardShape shape, int rank = 0)
    {
        var poster = shape == MediaCardShape.Vertical;
        var cover = BiliImageUrl.Resize(
            card.CoverUrl,
            poster ? PosterWidth : WideCoverWidth,
            poster ? PosterHeight : WideCoverHeight,
            BiliImageFormat.Jpeg);
        return new MediaCardItem(
            shape,
            card.Title,
            cover,
            card.Subtitle,
            Uri.TryCreate(card.Url, UriKind.Absolute, out var link) ? link : new Uri($"https://www.bilibili.com/bangumi/play/ss{card.SeasonId}"),
            StatsRight: card.CornerText,
            StatsRightColor: card.CornerTextColor ?? (IsScore(card.CornerText) ? ScoreColor : null),
            BadgeText: card.BadgeText,
            BadgeImageUrl: card.BadgeImageUrl,
            BadgeColor: card.BadgeColor,
            Rank: rank);
    }

    // Scores such as 9.6 are drawn in the rating orange even when the source gives no colour.
    private static bool IsScore(string? text)
        => text is { Length: > 0 and <= 4 } && double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _);
}
