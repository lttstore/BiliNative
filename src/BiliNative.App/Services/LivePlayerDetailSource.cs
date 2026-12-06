using BiliNative.App.Player;
using BiliNative.Network;
using BiliNative.Network.Media;
using BiliNative.Network.Models;
using NetVideoDetail = BiliNative.Network.Models.VideoDetail;

namespace BiliNative.App.Services;

/// <summary>Player panel data backed by the web video detail and comment APIs.</summary>
public sealed class LivePlayerDetailSource(BiliClient client) : IPlayerDetailSource
{
    /// <summary>Comment area closed by the uploader.</summary>
    private const int CommentsClosedCode = 12002;

    // Display sizes ×2 so the images stay sharp at 200% scaling.
    private const int CoverWidth = 1280;
    private const int CoverHeight = 720;
    private const int RelatedCoverWidth = 320;
    private const int RelatedCoverHeight = 180;
    private const int EpisodeCoverWidth = 320;
    private const int EpisodeCoverHeight = 180;
    private const int OwnerFaceSize = 96;
    private const int CommentFaceSize = 80;
    private const int CommentPictureSize = 480;
    private const int EmoteSize = 40;
    private const int LargeEmoteSize = 100;

    /// <summary>
    /// The detail endpoint does not list stream qualities, so the standard web ladder is offered until the play-url
    /// response supplies the real one.
    /// </summary>
    private static readonly IReadOnlyList<VideoQuality> StandardQualities =
    [
        new(112, "1080P 高码率", true),
        new(80, "1080P 高清", false),
        new(64, "720P 准高清", false),
        new(32, "480P 标清", false),
        new(16, "360P 流畅", false),
    ];

    private readonly Lock _gate = new();
    private NetVideoDetail? _lastDetail;
    private long _commentAid;
    private readonly Dictionary<CommentSort, List<string?>> _commentOffsets = [];

    public async Task<VideoDetail> GetDetailAsync(PlayerLaunchRequest request, CancellationToken cancellationToken)
    {
        var detail = await FetchAsync(request.Bvid, cancellationToken).ConfigureAwait(false);
        var owner = detail.Owner;
        var stat = detail.Stat;

        IReadOnlyList<VideoPart> parts = detail.Pages.Count > 0
            ? detail.Pages.Select(p => new VideoPart(p.Cid, p.Page, p.Title, p.DurationSeconds, EpisodeCover(p.FirstFrameUrl))).ToList()
            : [new VideoPart(detail.Cid, 1, detail.Title, detail.DurationSeconds, EpisodeCover(detail.CoverUrl))];

        return new VideoDetail(
            Bvid: detail.Bvid,
            Aid: detail.Aid,
            Title: detail.Title,
            Description: detail.Description,
            Cover: BiliImageUrl.Resize(detail.CoverUrl, CoverWidth, CoverHeight, BiliImageFormat.Jpeg),
            PublishTime: detail.PublishedAt,
            Copyright: detail.Copyright,
            Owner: new VideoOwner(
                owner.Mid,
                owner.Name,
                BiliImageUrl.Resize(owner.FaceUrl, OwnerFaceSize, OwnerFaceSize, BiliImageFormat.Jpeg),
                detail.OwnerFollowerCount,
                Likes: detail.OwnerLikeCount),
            Stat: new VideoStat(stat.View, stat.Danmaku, stat.Reply, stat.Like, stat.Coin, stat.Favorite, stat.Share),
            Parts: parts,
            Qualities: StandardQualities,
            IsVipUser: false)
        {
            Season = ToSeason(detail.UgcSeason),
        };
    }

    private static VideoSeason? ToSeason(UgcSeasonSummary? season)
    {
        if (season is null)
        {
            return null;
        }
        var sections = season.Sections
            .Select(s => new SeasonSection(
                // A collection that is not divided has one section, named after nothing the viewer chose.
                season.Sections.Count > 1 ? s.Title : string.Empty,
                s.Episodes
                    .Where(e => !string.IsNullOrEmpty(e.Bvid))
                    .Select(e => new SeasonEpisode(e.Bvid, e.Aid, e.Cid, e.Title, EpisodeCover(e.CoverUrl), e.DurationSeconds))
                    .ToList()))
            .Where(s => s.Episodes.Count > 0)
            .ToList();
        return sections.Count > 0 ? new VideoSeason(season.Id, season.Title, sections) : null;
    }

    private static string? EpisodeCover(string url) =>
        string.IsNullOrEmpty(url) ? null : BiliImageUrl.Resize(url, EpisodeCoverWidth, EpisodeCoverHeight, BiliImageFormat.Jpeg);

    public Task<PlayerInfo> GetPlayerInfoAsync(long aid, long cid, CancellationToken cancellationToken) =>
        client.Player.GetPlayerInfoAsync(aid, cid, cancellationToken);

    public async Task<IReadOnlyList<RelatedVideo>> GetRelatedAsync(string bvid, CancellationToken cancellationToken)
    {
        var detail = await GetCachedAsync(bvid, cancellationToken).ConfigureAwait(false);
        return detail.Related.Select(card => new RelatedVideo(
            Bvid: card.Bvid,
            Cid: card.Cid,
            Title: card.Title,
            Cover: BiliImageUrl.Resize(card.CoverUrl, RelatedCoverWidth, RelatedCoverHeight, BiliImageFormat.Jpeg),
            OwnerName: card.Owner.Name,
            View: card.Stat.View,
            Danmaku: card.Stat.Danmaku,
            DurationSeconds: card.DurationSeconds)).ToList();
    }

    public async Task<CommentPage> GetCommentsAsync(long aid, CommentSort sort, int page, CancellationToken cancellationToken)
    {
        string? offset;
        lock (_gate)
        {
            if (_commentAid != aid)
            {
                _commentAid = aid;
                _commentOffsets.Clear();
            }

            var offsets = _commentOffsets.GetValueOrDefault(sort);
            if (page == 1)
            {
                offset = null;
            }
            else if (offsets is not null && page - 1 < offsets.Count)
            {
                offset = offsets[page - 1];
            }
            else
            {
                // The API pages by cursor, so only the page after the last loaded one can be requested.
                return new CommentPage(0, [], false);
            }
        }

        CommentListPage result;
        try
        {
            result = await client.Comments
                .GetVideoCommentsAsync(aid, sort == CommentSort.Newest ? CommentOrder.Newest : CommentOrder.Hot, offset, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (BiliApiException ex) when (ex.Code == CommentsClosedCode)
        {
            return new CommentPage(0, [], false);
        }

        lock (_gate)
        {
            if (_commentAid == aid)
            {
                if (!_commentOffsets.TryGetValue(sort, out var offsets))
                {
                    _commentOffsets[sort] = offsets = [];
                }

                // offsets[n] is the cursor that opens page n + 1; page 1 needs none.
                if (offsets.Count == 0)
                {
                    offsets.Add(null);
                }

                if (offsets.Count > page)
                {
                    offsets.RemoveRange(page, offsets.Count - page);
                }

                offsets.Add(result.NextOffset);
            }
        }

        var items = result.Items.Select(ToComment).ToList();
        return new CommentPage(result.TotalCount, items, !result.IsEnd && result.NextOffset is not null);
    }

    /// <summary>Related videos come from the same response as the detail, so the one just loaded is reused.</summary>
    private Task<NetVideoDetail> GetCachedAsync(string bvid, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_lastDetail is { } cached && string.Equals(cached.Bvid, bvid, StringComparison.Ordinal))
            {
                return Task.FromResult(cached);
            }
        }

        return FetchAsync(bvid, cancellationToken);
    }

    private async Task<NetVideoDetail> FetchAsync(string bvid, CancellationToken cancellationToken)
    {
        var detail = await client.Video.GetDetailAsync(bvid, cancellationToken).ConfigureAwait(false);
        lock (_gate)
        {
            _lastDetail = detail;
        }

        return detail;
    }

    public async Task<ReplyPage> GetRepliesAsync(long aid, long rootId, int page, CancellationToken cancellationToken)
    {
        var result = await client.Comments.GetRepliesAsync(aid, rootId, page, cancellationToken).ConfigureAwait(false);
        return new ReplyPage(result.TotalCount, result.Items.Select(ToComment).ToList(), result.HasMore);
    }

    public async Task<DialogPage> GetDialogAsync(long aid, long rootId, long dialogId, long? minFloor, CancellationToken cancellationToken)
    {
        var result = await client.Comments.GetDialogAsync(aid, rootId, dialogId, minFloor, cancellationToken).ConfigureAwait(false);
        return new DialogPage(result.Items.Select(ToComment).ToList(), result.NextMinFloor);
    }

    internal static VideoComment ToComment(Comment comment) => new(
        Id: comment.Id,
        UserName: comment.User.Name,
        Face: Face(comment),
        Content: comment.Message,
        Emotes: ToEmotes(comment),
        Time: comment.PostedAt,
        Like: comment.LikeCount,
        ReplyCount: comment.ReplyCount,
        Replies: comment.Replies.Select(ToComment).ToList())
    {
        Attitude = comment.Attitude,
        Level = comment.User.Level,
        IsSenior = comment.User.IsSenior,
        NameColor = comment.User.NameColor,
        Pictures = comment.Pictures.Select(ToPicture).ToList(),
        Labels = comment.Labels,
        ReplyEntryText = comment.ReplyEntryText,
        Location = comment.Location,
        IsReplyToReply = comment.ParentId != 0 && comment.ParentId != comment.RootId,
        RootId = comment.RootId,
        DialogId = comment.DialogId,
    };

    /// <summary>
    /// Requests a thumbnail whose shorter side is at most <see cref="CommentPictureSize"/>; a very long picture is
    /// further limited to three times that on its longer side.
    /// </summary>
    private static CommentPicture ToPicture(BiliNative.Network.Models.CommentPicture picture)
    {
        var shorter = Math.Min(picture.Width, picture.Height);
        var longer = Math.Max(picture.Width, picture.Height);
        if (shorter <= 0)
        {
            return new CommentPicture(picture.Url, picture.Url, picture.Width, picture.Height);
        }
        var scale = Math.Min(1d, Math.Min((double)CommentPictureSize / shorter, 3d * CommentPictureSize / longer));
        var width = Math.Max(1, (int)(picture.Width * scale));
        var height = Math.Max(1, (int)(picture.Height * scale));
        var thumbnail = BiliImageUrl.Resize(picture.Url, width, height, BiliImageFormat.WebP, crop: false);
        return new CommentPicture(thumbnail, picture.Url, picture.Width, picture.Height);
    }

    private static string Face(Comment comment) =>
        BiliImageUrl.Resize(comment.User.AvatarUrl, CommentFaceSize, CommentFaceSize, BiliImageFormat.Jpeg);

    private static List<CommentEmoteImage> ToEmotes(Comment comment) => comment.Emotes
        .Select(e => new CommentEmoteImage(
            e.Text,
            BiliImageUrl.Resize(e.ImageUrl, e.IsLarge ? LargeEmoteSize : EmoteSize, e.IsLarge ? LargeEmoteSize : EmoteSize, BiliImageFormat.WebP, crop: false),
            e.IsLarge))
        .ToList();
}
