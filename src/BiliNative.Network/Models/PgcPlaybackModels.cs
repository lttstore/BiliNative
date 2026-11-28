namespace BiliNative.Network.Models;

/// <summary>Kind of a season (<c>type</c> / <c>season_type</c>).</summary>
public enum PgcSeasonType
{
    Unknown = 0,
    Bangumi = 1,
    Movie = 2,
    Documentary = 3,
    Guochuang = 4,
    TvSeries = 5,
    Variety = 7,
}

/// <summary>Who may watch an episode in full.</summary>
public enum PgcEpisodeAccess
{
    /// <summary><c>status</c> 2: free (including 限免 and trailers).</summary>
    Free,

    /// <summary><c>status</c> 13: big members only; others receive a short MP4 preview.</summary>
    VipOnly,

    /// <summary>Any other status: paid, ticket or pack content.</summary>
    Paid,
}

/// <summary>A start / end range in seconds, e.g. the opening or ending of an episode.</summary>
public readonly record struct PgcTimeRange(int StartSeconds, int EndSeconds)
{
    public bool IsEmpty => EndSeconds <= StartSeconds;

    public override string ToString() => $"{StartSeconds}-{EndSeconds}";
}

/// <summary>One episode of a season: a main episode or an entry of a 预告 / 花絮 / PV section.</summary>
/// <param name="Title">Episode index as the server writes it, e.g. "1", "OP4" or "预告".</param>
/// <param name="ShowTitle">Display title such as 第1话 风起天南.</param>
/// <param name="Status">Raw <c>status</c>; see <see cref="Access"/>.</param>
/// <param name="BadgeText">Corner badge such as 会员 / 限免 / 预告; null when none.</param>
/// <param name="BadgeColor">Badge background as #RRGGBB; null when none.</param>
public sealed record PgcEpisode(
    long EpisodeId,
    long Aid,
    string Bvid,
    long Cid,
    string Title,
    string LongTitle,
    string ShowTitle,
    string CoverUrl,
    int DurationSeconds,
    DateTimeOffset PublishedAt,
    int Status,
    string? BadgeText,
    string? BadgeColor,
    int Width,
    int Height)
{
    /// <summary>Opening the player may skip; empty when the season gives none.</summary>
    public PgcTimeRange Opening { get; init; }

    /// <summary>Ending the player may skip; empty when the season gives none.</summary>
    public PgcTimeRange Ending { get; init; }

    /// <summary>Viewers may send danmaku on this episode.</summary>
    public bool AllowDanmaku { get; init; } = true;

    public PgcEpisodeAccess Access => Status switch
    {
        2 => PgcEpisodeAccess.Free,
        13 => PgcEpisodeAccess.VipOnly,
        _ => PgcEpisodeAccess.Paid,
    };

    /// <summary>Web page of the episode (https).</summary>
    public string Url => $"https://www.bilibili.com/bangumi/play/ep{EpisodeId}";
}

/// <summary>A section of a season besides the main episodes (预告, 花絮, PV, OP / ED).</summary>
public sealed record PgcSection(long Id, string Title, int Type, IReadOnlyList<PgcEpisode> Episodes);

/// <summary>Another season of the same series (第二季, 剧场版 …).</summary>
public sealed record PgcSeriesSeason(long SeasonId, string Title, string CoverUrl, string? BadgeText);

/// <summary>Counters of a season.</summary>
/// <param name="Followers">追番 / 追剧 count.</param>
/// <param name="FollowText">Ready-made follower line such as 941.2万系列追番.</param>
public sealed record PgcSeasonStat(long Views, long Danmaku, long Coins, long Likes, long Replies, long Shares, long Followers, string FollowText);

/// <summary>Rights of a season.</summary>
/// <param name="AllowDownload">The season may be cached offline.</param>
/// <param name="OnlyVipDownload">Only big members may cache it.</param>
/// <param name="AllowComments">The comment area is open.</param>
public sealed record PgcSeasonRights(bool CanWatch, bool AllowDownload, bool OnlyVipDownload, bool AllowComments);

/// <summary>The viewer's relation to a season.</summary>
/// <param name="IsLoggedIn">The answer was made for a logged-in viewer.</param>
/// <param name="IsFollowing">The season is in the viewer's 追番 / 追剧 list.</param>
/// <param name="FollowStatus">1 想看, 2 在看, 3 看过 while followed; 0 otherwise.</param>
/// <param name="HasPaid">The viewer bought the season.</param>
/// <param name="IsAreaLimited">The season is not available in the viewer's region.</param>
/// <param name="LastEpisodeId">Episode watched last; 0 when none.</param>
/// <param name="LastPositionSeconds">Position in <paramref name="LastEpisodeId"/>.</param>
public sealed record PgcUserStatus(
    bool IsLoggedIn,
    bool IsFollowing,
    int FollowStatus,
    bool HasPaid,
    bool IsAreaLimited,
    long LastEpisodeId,
    long LastPositionSeconds);

/// <summary>A season (番剧 / 影视) with its episodes.</summary>
/// <param name="Title">Series title, e.g. 名侦探柯南.</param>
/// <param name="SeasonTitle">Title of this season within the series, e.g. TV版.</param>
/// <param name="Score">Rating out of 10; 0 when unrated.</param>
/// <param name="UpdateNote">Schedule or progress line, e.g. 每周六19:30更新 or 全52话.</param>
/// <param name="PaymentTip">Why the episodes are restricted (大会员专享观看特权哦~); null when free.</param>
/// <param name="Episodes">Main episodes in order.</param>
/// <param name="Sections">Other sections (预告, 花絮, PV …).</param>
/// <param name="Series">Every season of the series including this one.</param>
/// <param name="Publisher">Uploader account of the season (e.g. 哔哩哔哩番剧); null when none.</param>
public sealed record PgcSeason(
    long SeasonId,
    long MediaId,
    PgcSeasonType Type,
    string Title,
    string SeasonTitle,
    string CoverUrl,
    string Evaluate,
    IReadOnlyList<string> Styles,
    IReadOnlyList<string> Areas,
    double Score,
    bool IsFinished,
    string UpdateNote,
    string? PaymentTip,
    PgcSeasonStat Stat,
    PgcSeasonRights Rights,
    PgcUserStatus UserStatus,
    IReadOnlyList<PgcEpisode> Episodes,
    IReadOnlyList<PgcSection> Sections,
    IReadOnlyList<PgcSeriesSeason> Series,
    VideoOwner? Publisher)
{
    /// <summary>Every episode: the main ones first, then those of the sections.</summary>
    public IEnumerable<PgcEpisode> AllEpisodes => Episodes.Concat(Sections.SelectMany(s => s.Episodes));

    /// <summary>The episode with <paramref name="episodeId"/> in any section; null when absent.</summary>
    public PgcEpisode? FindEpisode(long episodeId) => AllEpisodes.FirstOrDefault(e => e.EpisodeId == episodeId);

    public string Url => $"https://www.bilibili.com/bangumi/play/ss{SeasonId}";
}

/// <summary>Parameters of a PGC play URL request.</summary>
public sealed record PgcPlayUrlRequest
{
    public required long EpisodeId { get; init; }

    /// <summary>Part id of the episode; optional, the server resolves it from the episode.</summary>
    public long Cid { get; init; }

    /// <summary>Preferred quality; with DASH the server still lists every quality the viewer may watch.</summary>
    public int Quality { get; init; } = VideoQuality.P1080;

    public PlayUrlFormat Format { get; init; } = PlayUrlFormat.AllDash;

    public bool AllowFourK { get; init; } = true;
}

/// <summary>Kind of a skippable clip of an episode.</summary>
public enum PgcClipKind
{
    Opening,
    Ending,
    Other,
}

/// <summary>A skippable clip announced by the play URL (片头 / 片尾).</summary>
/// <param name="Toast">Text shown before skipping, e.g. 即将跳过片头.</param>
public sealed record PgcClip(PgcClipKind Kind, PgcTimeRange Range, string Toast);

/// <summary>Play URL of an episode.</summary>
/// <param name="Stream">
/// The streams in the same model as UGC videos, so quality, codec and CDN selection apply unchanged. A preview
/// carries progressive MP4 segments only.
/// </param>
/// <param name="IsPreview">
/// The viewer may not watch the whole episode: <paramref name="Stream"/> is a short clip (typically 3 or 6 minutes)
/// while <see cref="PlayUrlInfo.TimeLengthMilliseconds"/> stays the length of the full episode.
/// </param>
/// <param name="EpisodeStatus">Raw episode <c>status</c> (2 free, 13 big members only).</param>
/// <param name="IsVipViewer">The viewer is an active big member.</param>
/// <param name="LastEpisodeId">Episode the viewer watched last in this season; 0 when none.</param>
/// <param name="LastPositionMilliseconds">Position in <paramref name="LastEpisodeId"/>.</param>
public sealed record PgcPlayUrl(
    PlayUrlInfo Stream,
    long EpisodeId,
    long SeasonId,
    PgcSeasonType SeasonType,
    long Aid,
    string Bvid,
    long Cid,
    bool IsPreview,
    int EpisodeStatus,
    bool IsDrm,
    bool IsVipViewer,
    IReadOnlyList<PgcClip> Clips,
    long LastEpisodeId,
    long LastPositionMilliseconds)
{
    /// <summary>Length of what <see cref="Stream"/> actually plays: the preview clip, else the episode.</summary>
    public long PlayableMilliseconds => IsPreview && Stream.ProgressiveSegments.Count > 0
        ? Stream.ProgressiveSegments.Sum(s => s.LengthMilliseconds)
        : Stream.TimeLengthMilliseconds;
}
