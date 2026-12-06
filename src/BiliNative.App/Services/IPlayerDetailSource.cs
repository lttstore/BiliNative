using BiliNative.App.Player;
using BiliNative.Network.Models;

namespace BiliNative.App.Services;

/// <summary>Supplies everything the player window shows besides the video stream itself.</summary>
public interface IPlayerDetailSource
{
    Task<VideoDetail> GetDetailAsync(PlayerLaunchRequest request, CancellationToken cancellationToken);

    Task<IReadOnlyList<RelatedVideo>> GetRelatedAsync(string bvid, CancellationToken cancellationToken);

    /// <summary>What the player shows of a part beyond its streams: its chapters and its danmaku mask.</summary>
    Task<PlayerInfo> GetPlayerInfoAsync(long aid, long cid, CancellationToken cancellationToken);

    /// <param name="page">1-based page number.</param>
    Task<CommentPage> GetCommentsAsync(long aid, CommentSort sort, int page, CancellationToken cancellationToken);

    /// <summary>One page of the replies under the top-level comment <paramref name="rootId"/>.</summary>
    /// <param name="page">1-based page number.</param>
    Task<ReplyPage> GetRepliesAsync(long aid, long rootId, int page, CancellationToken cancellationToken);

    /// <summary>
    /// One page of the conversation <paramref name="dialogId"/> under the top-level comment
    /// <paramref name="rootId"/>, oldest reply first.
    /// </summary>
    /// <param name="minFloor"><see cref="DialogPage.NextMinFloor"/> of the previous page; null for the first.</param>
    Task<DialogPage> GetDialogAsync(long aid, long rootId, long dialogId, long? minFloor, CancellationToken cancellationToken);
}

public sealed record VideoOwner(long Mid, string Name, string? Face, long Fans, long Likes);

public sealed record VideoStat(long View, long Danmaku, long Reply, long Like, long Coin, long Favorite, long Share);

/// <param name="Cover">A frame from the start of the part, sized for the episode lists; null without one.</param>
public sealed record VideoPart(long Cid, int Page, string Title, int DurationSeconds, string? Cover = null);

/// <summary>A video of the collection (合集) the opened video belongs to.</summary>
/// <param name="Cid">Its first part.</param>
/// <param name="Cover">Sized for the episode lists.</param>
public sealed record SeasonEpisode(string Bvid, long Aid, long Cid, string Title, string? Cover, int DurationSeconds);

/// <summary>A section of a collection; the title is empty for a collection that is not divided.</summary>
public sealed record SeasonSection(string Title, IReadOnlyList<SeasonEpisode> Episodes);

/// <summary>The collection (合集) the opened video belongs to.</summary>
public sealed record VideoSeason(long Id, string Title, IReadOnlyList<SeasonSection> Sections);

/// <summary>A stream quality as returned by the play-url API.</summary>
/// <param name="Qn">Quality number (e.g. 80 = 1080P).</param>
/// <param name="Description">Player-side name, e.g. "720P 准高清".</param>
/// <param name="NeedVip">Requires a big-member subscription.</param>
public sealed record VideoQuality(int Qn, string Description, bool NeedVip);

/// <param name="Copyright">1 = original work (shows the reprint notice), 2 = reprint.</param>
public sealed record VideoDetail(
    string Bvid,
    long Aid,
    string Title,
    string Description,
    string? Cover,
    DateTimeOffset PublishTime,
    int Copyright,
    VideoOwner Owner,
    VideoStat Stat,
    IReadOnlyList<VideoPart> Parts,
    IReadOnlyList<VideoQuality> Qualities,
    bool IsVipUser)
{
    /// <summary>The collection the video belongs to; null when it is in none.</summary>
    public VideoSeason? Season { get; init; }
}

public sealed record RelatedVideo(string Bvid, long Cid, string Title, string? Cover, string OwnerName, long View, long Danmaku, int DurationSeconds);

public enum CommentSort
{
    Hot,
    Newest,
}

/// <summary>An emote used in a comment body as <c>[name]</c>; <paramref name="ImageUrl"/> is already sized for display.</summary>
public sealed record CommentEmoteImage(string Text, string ImageUrl, bool IsLarge);

/// <summary>A picture attached to a comment.</summary>
/// <param name="Url">Thumbnail, already sized for display.</param>
/// <param name="OriginalUrl">The picture at full resolution.</param>
/// <param name="Width">Width of the original in pixels.</param>
/// <param name="Height">Height of the original in pixels.</param>
public sealed record CommentPicture(string Url, string OriginalUrl, int Width, int Height);

/// <summary>
/// A top-level comment or a reply under one. The like state and the reply count change with the account's actions;
/// <see cref="Changed"/> tells the rows showing the comment.
/// </summary>
/// <param name="ReplyCount">Total number of replies under a top-level comment.</param>
/// <param name="Replies">The preview replies the list response carries for a top-level comment.</param>
public sealed record VideoComment(
    long Id,
    string UserName,
    string? Face,
    string Content,
    IReadOnlyList<CommentEmoteImage> Emotes,
    DateTimeOffset Time,
    long Like,
    int ReplyCount,
    IReadOnlyList<VideoComment> Replies)
{
    public long Like { get; set; } = Like;

    public int ReplyCount { get; set; } = ReplyCount;

    /// <summary>Whether the logged-in account liked or disliked the comment.</summary>
    public CommentAttitude Attitude { get; set; }

    /// <summary>Raised on the UI thread after <see cref="NotifyChanged"/>.</summary>
    public event Action? Changed;

    /// <summary>Tells the rows showing the comment that its like state or reply count changed.</summary>
    public void NotifyChanged() => Changed?.Invoke();

    /// <summary>Account level, 0-6.</summary>
    public int Level { get; init; }

    /// <summary>Senior member, marked with a lightning bolt on the level badge.</summary>
    public bool IsSenior { get; init; }

    /// <summary>Name colour of a subscriber (<c>#RRGGBB</c>); null for the default colour.</summary>
    public string? NameColor { get; init; }

    public IReadOnlyList<CommentPicture> Pictures { get; init; } = [];

    /// <summary>Label chips under the comment, e.g. UP主觉得很赞.</summary>
    public IReadOnlyList<string> Labels { get; init; } = [];

    /// <summary>
    /// Label of the entry to the full reply list (e.g. 共5条回复); null when the response has none or the count has
    /// changed since.
    /// </summary>
    public string? ReplyEntryText { get; set; }

    /// <summary>The commenter's IP region (e.g. IP属地：广东), shown after the time; null when unknown.</summary>
    public string? Location { get; init; }

    /// <summary>A reply that answers another reply rather than the top-level comment.</summary>
    public bool IsReplyToReply { get; init; }

    /// <summary>Id of the top-level comment a reply belongs to; 0 for a top-level comment.</summary>
    public long RootId { get; init; }

    /// <summary>Id of the conversation a reply belongs to; 0 for a top-level comment.</summary>
    public long DialogId { get; init; }
}

public sealed record CommentPage(long Total, IReadOnlyList<VideoComment> Items, bool HasMore);

public sealed record ReplyPage(int Total, IReadOnlyList<VideoComment> Items, bool HasMore);

/// <param name="NextMinFloor">Where the next page starts; null on the last page.</param>
public sealed record DialogPage(IReadOnlyList<VideoComment> Items, long? NextMinFloor);
