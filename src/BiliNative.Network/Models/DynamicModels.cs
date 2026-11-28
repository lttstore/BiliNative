namespace BiliNative.Network.Models;

/// <summary>Content filter of the following feed (<c>feed/all</c> <c>type</c>).</summary>
public enum DynamicFeedType
{
    /// <summary>综合: every dynamic.</summary>
    All,

    /// <summary>视频: video uploads only.</summary>
    Video,
}

/// <summary>What a dynamic is, from its <c>DYNAMIC_TYPE_*</c>.</summary>
public enum DynamicKind
{
    /// <summary>A type this library does not tell apart; shown through its text and <see cref="DynamicItem.Content"/>.</summary>
    Other,

    /// <summary>A forward; <see cref="DynamicItem.Original"/> is the forwarded dynamic.</summary>
    Forward,

    Video,

    /// <summary>Text with pictures (draw / opus).</summary>
    Draw,

    /// <summary>Text only.</summary>
    Word,

    /// <summary>An article (专栏).</summary>
    Article,

    /// <summary>A live stream that started (直播推荐) or a shared live room.</summary>
    Live,

    /// <summary>A new episode of a followed bangumi or film.</summary>
    Pgc,

    /// <summary>A new video of a followed collection (合集更新).</summary>
    UgcSeason,

    /// <summary>A course update.</summary>
    Courses,

    Music,

    /// <summary>A forwarded dynamic that was deleted or cannot be shown; <see cref="DynamicUnavailableContent.Tips"/> says why.</summary>
    Unavailable,
}

/// <summary>One page of a dynamic feed.</summary>
/// <param name="Offset">Value to pass to get the next page; null when the server returned none.</param>
/// <param name="UpdateBaseline">Id of the newest dynamic of the following feed (<c>update_baseline</c>).</param>
public sealed record DynamicFeedPage(IReadOnlyList<DynamicItem> Items, string? Offset, bool HasMore, string? UpdateBaseline = null);

/// <summary>A dynamic of the web feed (<c>x/polymer/web-dynamic</c>).</summary>
public sealed record DynamicItem
{
    /// <summary><c>id_str</c>; empty for a deleted forwarded original.</summary>
    public required string Id { get; init; }

    public required DynamicKind Kind { get; init; }

    /// <summary>The raw <c>DYNAMIC_TYPE_*</c> value.</summary>
    public required string TypeName { get; init; }

    public required DynamicAuthor Author { get; init; }

    /// <summary>Title of an opus or article; null without one.</summary>
    public string? Title { get; init; }

    /// <summary>The text (desc, or the opus summary); null without text.</summary>
    public DynamicRichText? Text { get; init; }

    /// <summary>The main card (video, pictures, live room, …); null for plain text and forwards.</summary>
    public DynamicContent? Content { get; init; }

    /// <summary>Attached card under the content (reservation, goods, vote, game, video).</summary>
    public DynamicAttachment? Attachment { get; init; }

    public DynamicTopic? Topic { get; init; }

    /// <summary>The forwarded dynamic of a <see cref="DynamicKind.Forward"/>.</summary>
    public DynamicItem? Original { get; init; }

    /// <summary>Counters; zero for a forwarded original, which carries none.</summary>
    public DynamicStat Stat { get; init; } = DynamicStat.Empty;

    /// <summary>Web page of the dynamic (https), or null.</summary>
    public string? Url { get; init; }

    /// <summary>Pinned to the top of the author's space.</summary>
    public bool IsPinned { get; init; }
}

/// <param name="FaceUrl">Avatar (https); a season cover for bangumi updates.</param>
/// <param name="PublishText">Time line under the name, e.g. "3小时前 · 投稿了视频".</param>
/// <param name="NameColor">Nickname colour of a VIP (#RRGGBB), or null.</param>
public sealed record DynamicAuthor(long Mid, string Name, string FaceUrl, string PublishText, DateTimeOffset PublishedAt, string? NameColor);

/// <param name="IsLiked">Whether the logged-in account liked the dynamic.</param>
public sealed record DynamicStat(long Forward, long Comment, long Like, bool IsLiked)
{
    public static DynamicStat Empty { get; } = new(0, 0, 0, false);
}

public sealed record DynamicTopic(string Name, string? Url);

/// <summary>Text of a dynamic split into typed nodes.</summary>
/// <param name="IsTruncated">The server sent a shortened text; the full one is on the dynamic's web page.</param>
public sealed record DynamicRichText(string PlainText, IReadOnlyList<DynamicTextNode> Nodes, bool IsTruncated);

/// <summary>Node kinds of a dynamic text (<c>RICH_TEXT_NODE_TYPE_*</c>).</summary>
public enum DynamicTextNodeKind
{
    Text,

    /// <summary>@user; <see cref="DynamicTextNode.Rid"/> is the user id.</summary>
    Mention,

    Topic,
    Emoji,

    /// <summary>Web link.</summary>
    Link,

    /// <summary>Link to a video; <see cref="DynamicTextNode.Rid"/> is the BV id when known.</summary>
    Video,

    /// <summary>Link to an article.</summary>
    Article,

    /// <summary>Interactive lottery (互动抽奖).</summary>
    Lottery,

    Vote,
    Goods,

    /// <summary>查看图片: <see cref="DynamicTextNode.Pictures"/> holds the pictures.</summary>
    Pictures,

    /// <summary>Any other kind with a link, e.g. a season or a mail address.</summary>
    Other,
}

/// <param name="Url">Target of a link node (https), or null.</param>
/// <param name="EmojiUrl">Image of an emoji node.</param>
/// <param name="IsLargeEmoji">Emoji drawn at the large size.</param>
public sealed record DynamicTextNode(
    DynamicTextNodeKind Kind,
    string Text,
    string? Url = null,
    string? Rid = null,
    string? EmojiUrl = null,
    bool IsLargeEmoji = false,
    IReadOnlyList<DynamicPicture>? Pictures = null);

/// <param name="Url">Original picture (https).</param>
public sealed record DynamicPicture(string Url, int Width, int Height);

/// <summary>Main card of a dynamic.</summary>
public abstract record DynamicContent;

/// <summary>A video (投稿视频 or 合集更新).</summary>
/// <param name="PlayText">Play count as the server formats it, e.g. "1.2万".</param>
public sealed record DynamicVideoContent(
    string Bvid,
    long Aid,
    string Title,
    string CoverUrl,
    string DurationText,
    string PlayText,
    string DanmakuText,
    string? BadgeText,
    string? Url) : DynamicContent;

public sealed record DynamicPicturesContent(IReadOnlyList<DynamicPicture> Pictures) : DynamicContent;

/// <summary>A live room.</summary>
/// <param name="StatusText">e.g. "1.2万人看过"; empty when unknown.</param>
public sealed record DynamicLiveContent(long RoomId, string Title, string CoverUrl, string AreaName, string StatusText, bool IsLive, string Url) : DynamicContent;

/// <summary>A bangumi or film episode.</summary>
public sealed record DynamicPgcContent(long SeasonId, long EpisodeId, string Title, string CoverUrl, string? BadgeText, string PlayText, string DanmakuText, string? Url) : DynamicContent;

/// <summary>A link card: article, course, music, favorite folder, charging post or any other generic card.</summary>
/// <param name="CoverUrl">Cover (https), or empty.</param>
public sealed record DynamicLinkContent(string Title, string Description, string CoverUrl, string? BadgeText, string? Url) : DynamicContent;

/// <summary>A dynamic that cannot be shown (deleted, blocked).</summary>
public sealed record DynamicUnavailableContent(string Tips) : DynamicContent;

/// <summary>Kinds of attached cards (<c>ADDITIONAL_TYPE_*</c>).</summary>
public enum DynamicAttachmentKind
{
    Other,
    Reserve,
    Goods,
    Vote,
    Game,
    Video,
}

/// <summary>An attached card.</summary>
/// <param name="HeadText">Small caption above the card, e.g. "相关游戏"; may be empty.</param>
/// <param name="Url">Target (https), or null.</param>
/// <param name="Bvid">BV id of an attached video, when known.</param>
public sealed record DynamicAttachment(
    DynamicAttachmentKind Kind,
    string HeadText,
    string Title,
    string Description,
    string CoverUrl,
    string? Url,
    string? Bvid = null);

/// <summary>Top of the dynamic page: followed uploaders with new dynamics and followed rooms that are live.</summary>
/// <param name="LiveCount">Number of followed rooms that are live; may exceed <see cref="LiveUsers"/>.</param>
public sealed record DynamicPortal(IReadOnlyList<DynamicUpdatedUp> Ups, IReadOnlyList<DynamicLiveUser> LiveUsers, int LiveCount);

/// <param name="HasUpdate">Has dynamics the account has not seen yet.</param>
public sealed record DynamicUpdatedUp(long Mid, string Name, string FaceUrl, bool HasUpdate);

public sealed record DynamicLiveUser(long Mid, string Name, string FaceUrl, string Title, long RoomId, string Url);
