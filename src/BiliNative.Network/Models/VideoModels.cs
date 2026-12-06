namespace BiliNative.Network.Models;

/// <summary>Uploader summary.</summary>
public sealed record VideoOwner(long Mid, string Name, string FaceUrl);

/// <summary>Counters shown on a video card.</summary>
public sealed record VideoCardStat(long View, long Danmaku, long Like);

/// <summary>A video entry as shown in feeds and related lists.</summary>
public sealed record VideoCard
{
    public required string Bvid { get; init; }

    public long Aid { get; init; }

    public long Cid { get; init; }

    public required string Title { get; init; }

    /// <summary>Cover URL (https). Use <see cref="Media.BiliImageUrl.Resize"/> to request a display-sized copy.</summary>
    public required string CoverUrl { get; init; }

    public int DurationSeconds { get; init; }

    public DateTimeOffset PublishedAt { get; init; }

    public required VideoOwner Owner { get; init; }

    public required VideoCardStat Stat { get; init; }

    /// <summary>Recommendation reason (e.g. "1万点赞"); null when none.</summary>
    public string? RecommendReason { get; init; }

    /// <summary>True when the viewer follows the uploader (always false while anonymous).</summary>
    public bool IsFollowed { get; init; }
}

/// <summary>Full statistics of a video.</summary>
public sealed record VideoStatistics(long View, long Danmaku, long Reply, long Favorite, long Coin, long Share, long Like);

/// <summary>One part (分P) of a video.</summary>
public sealed record VideoPage(long Cid, int Page, string Title, int DurationSeconds, int Width, int Height, int Rotate)
{
    /// <summary>A frame from the start of the part, which serves as its cover; empty when the server has none.</summary>
    public string FirstFrameUrl { get; init; } = string.Empty;
}

/// <summary>A tag attached to a video.</summary>
public sealed record VideoTag(long Id, string Name, string? Type, string? JumpUrl);

/// <summary>One episode of a UGC collection (合集).</summary>
public sealed record UgcSeasonEpisode(long Id, long Aid, long Cid, string Bvid, string Title, string CoverUrl, int DurationSeconds);

/// <summary>A section of a UGC collection.</summary>
public sealed record UgcSeasonSection(long Id, string Title, IReadOnlyList<UgcSeasonEpisode> Episodes);

/// <summary>Collection (合集) the video belongs to.</summary>
public sealed record UgcSeasonSummary
{
    public long Id { get; init; }

    public required string Title { get; init; }

    public required string CoverUrl { get; init; }

    public string Intro { get; init; } = string.Empty;

    public int EpisodeCount { get; init; }

    public long View { get; init; }

    public bool IsPaid { get; init; }

    public required IReadOnlyList<UgcSeasonSection> Sections { get; init; }
}

/// <summary>Video detail page data: archive info, parts, tags, collection and related videos.</summary>
public sealed record VideoDetail
{
    public required string Bvid { get; init; }

    public long Aid { get; init; }

    /// <summary>cid of the first part.</summary>
    public long Cid { get; init; }

    public required string Title { get; init; }

    public required string CoverUrl { get; init; }

    public string Description { get; init; } = string.Empty;

    public DateTimeOffset PublishedAt { get; init; }

    public int DurationSeconds { get; init; }

    public string? CategoryName { get; init; }

    /// <summary>1 = original, 2 = repost.</summary>
    public int Copyright { get; init; }

    public int Width { get; init; }

    public int Height { get; init; }

    public required VideoOwner Owner { get; init; }

    /// <summary>Uploader follower count from the detail card.</summary>
    public long OwnerFollowerCount { get; init; }

    /// <summary>Total likes the uploader has received, from the detail card.</summary>
    public long OwnerLikeCount { get; init; }

    public required VideoStatistics Stat { get; init; }

    public required IReadOnlyList<VideoPage> Pages { get; init; }

    public required IReadOnlyList<VideoTag> Tags { get; init; }

    public UgcSeasonSummary? UgcSeason { get; init; }

    public required IReadOnlyList<VideoCard> Related { get; init; }
}
