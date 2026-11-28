using System.Text.Json.Serialization;

namespace BiliNative.Network.Internal.Json;

/// <summary><c>result</c> of <c>/pgc/view/web/season</c>.</summary>
internal sealed class PgcSeasonData : BiliPayload
{
    [JsonPropertyName("season_id")]
    public long SeasonId { get; init; }

    [JsonPropertyName("media_id")]
    public long MediaId { get; init; }

    [JsonPropertyName("type")]
    public int Type { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("season_title")]
    public string? SeasonTitle { get; init; }

    [JsonPropertyName("cover")]
    public string? Cover { get; init; }

    [JsonPropertyName("evaluate")]
    public string? Evaluate { get; init; }

    [JsonPropertyName("subtitle")]
    public string? Subtitle { get; init; }

    [JsonPropertyName("link")]
    public string? Link { get; init; }

    [JsonPropertyName("styles")]
    public List<string>? Styles { get; init; }

    [JsonPropertyName("areas")]
    public List<PgcAreaDto>? Areas { get; init; }

    [JsonPropertyName("rating")]
    public PgcRatingDto? Rating { get; init; }

    [JsonPropertyName("publish")]
    public PgcPublishDto? Publish { get; init; }

    [JsonPropertyName("new_ep")]
    public PgcSeasonNewEpisodeDto? NewEpisode { get; init; }

    [JsonPropertyName("stat")]
    public PgcSeasonStatDto? Stat { get; init; }

    [JsonPropertyName("rights")]
    public PgcSeasonRightsDto? Rights { get; init; }

    [JsonPropertyName("payment")]
    public PgcPaymentDto? Payment { get; init; }

    [JsonPropertyName("up_info")]
    public PgcUpInfoDto? UpInfo { get; init; }

    [JsonPropertyName("user_status")]
    public PgcUserStatusData? UserStatus { get; init; }

    [JsonPropertyName("episodes")]
    public List<PgcEpisodeDto>? Episodes { get; init; }

    [JsonPropertyName("section")]
    public List<PgcSectionDto>? Sections { get; init; }

    [JsonPropertyName("seasons")]
    public List<PgcSeriesSeasonDto>? Seasons { get; init; }

    internal override bool HasContent() => SeasonId > 0;
}

internal sealed class PgcAreaDto
{
    [JsonPropertyName("id")]
    public int Id { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }
}

internal sealed class PgcRatingDto
{
    [JsonPropertyName("score")]
    public double Score { get; init; }

    [JsonPropertyName("count")]
    public long Count { get; init; }
}

internal sealed class PgcPublishDto
{
    [JsonPropertyName("is_finish")]
    public int IsFinish { get; init; }

    [JsonPropertyName("pub_time")]
    public string? PubTime { get; init; }
}

internal sealed class PgcSeasonNewEpisodeDto
{
    [JsonPropertyName("id")]
    public long Id { get; init; }

    [JsonPropertyName("desc")]
    public string? Desc { get; init; }
}

internal sealed class PgcSeasonStatDto
{
    [JsonPropertyName("views")]
    public long Views { get; init; }

    [JsonPropertyName("danmakus")]
    public long Danmakus { get; init; }

    [JsonPropertyName("coins")]
    public long Coins { get; init; }

    [JsonPropertyName("likes")]
    public long Likes { get; init; }

    [JsonPropertyName("reply")]
    public long Reply { get; init; }

    [JsonPropertyName("share")]
    public long Share { get; init; }

    /// <summary>Follower count of the season (追番 / 追剧).</summary>
    [JsonPropertyName("favorites")]
    public long Favorites { get; init; }

    [JsonPropertyName("follow_text")]
    public string? FollowText { get; init; }
}

internal sealed class PgcSeasonRightsDto
{
    [JsonPropertyName("can_watch")]
    public int CanWatch { get; init; }

    [JsonPropertyName("allow_download")]
    public int AllowDownload { get; init; }

    [JsonPropertyName("only_vip_download")]
    public int OnlyVipDownload { get; init; }

    [JsonPropertyName("allow_review")]
    public int AllowReview { get; init; }
}

internal sealed class PgcPaymentDto
{
    [JsonPropertyName("tip")]
    public string? Tip { get; init; }

    [JsonPropertyName("vip_promotion")]
    public string? VipPromotion { get; init; }
}

internal sealed class PgcUpInfoDto
{
    [JsonPropertyName("mid")]
    public long Mid { get; init; }

    [JsonPropertyName("uname")]
    public string? Name { get; init; }

    [JsonPropertyName("avatar")]
    public string? Avatar { get; init; }

    [JsonPropertyName("follower")]
    public long Follower { get; init; }
}

/// <summary><c>user_status</c> of the season detail, and the answer of the season user status endpoint.</summary>
internal sealed class PgcUserStatusData : BiliPayload
{
    [JsonPropertyName("login")]
    public int Login { get; init; }

    [JsonPropertyName("follow")]
    public int Follow { get; init; }

    [JsonPropertyName("follow_status")]
    public int FollowStatus { get; init; }

    [JsonPropertyName("pay")]
    public int Pay { get; init; }

    [JsonPropertyName("sponsor")]
    public int Sponsor { get; init; }

    [JsonPropertyName("area_limit")]
    public int AreaLimit { get; init; }

    [JsonPropertyName("progress")]
    public PgcProgressDto? Progress { get; init; }
}

internal sealed class PgcProgressDto
{
    [JsonPropertyName("last_ep_id")]
    public long LastEpisodeId { get; init; }

    [JsonPropertyName("last_ep_index")]
    public string? LastEpisodeIndex { get; init; }

    /// <summary>Seconds into the last episode.</summary>
    [JsonPropertyName("last_time")]
    public long LastTime { get; init; }
}

internal sealed class PgcEpisodeDto
{
    [JsonPropertyName("ep_id")]
    public long EpisodeId { get; init; }

    [JsonPropertyName("aid")]
    public long Aid { get; init; }

    [JsonPropertyName("bvid")]
    public string? Bvid { get; init; }

    [JsonPropertyName("cid")]
    public long Cid { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("long_title")]
    public string? LongTitle { get; init; }

    [JsonPropertyName("show_title")]
    public string? ShowTitle { get; init; }

    [JsonPropertyName("cover")]
    public string? Cover { get; init; }

    /// <summary>Milliseconds.</summary>
    [JsonPropertyName("duration")]
    public long Duration { get; init; }

    [JsonPropertyName("pub_time")]
    public long PubTime { get; init; }

    [JsonPropertyName("status")]
    public int Status { get; init; }

    [JsonPropertyName("badge_info")]
    public PgcBadgeDto? BadgeInfo { get; init; }

    [JsonPropertyName("section_type")]
    public int SectionType { get; init; }

    [JsonPropertyName("dimension")]
    public DimensionDto? Dimension { get; init; }

    [JsonPropertyName("skip")]
    public PgcSkipDto? Skip { get; init; }

    [JsonPropertyName("rights")]
    public PgcEpisodeRightsDto? Rights { get; init; }
}

internal sealed class PgcEpisodeRightsDto
{
    [JsonPropertyName("allow_dm")]
    public int AllowDanmaku { get; init; } = 1;
}

internal sealed class PgcSkipDto
{
    [JsonPropertyName("op")]
    public PgcRangeDto? Opening { get; init; }

    [JsonPropertyName("ed")]
    public PgcRangeDto? Ending { get; init; }
}

internal sealed class PgcRangeDto
{
    [JsonPropertyName("start")]
    public int Start { get; init; }

    [JsonPropertyName("end")]
    public int End { get; init; }
}

internal sealed class PgcSectionDto
{
    [JsonPropertyName("id")]
    public long Id { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("type")]
    public int Type { get; init; }

    [JsonPropertyName("episodes")]
    public List<PgcEpisodeDto>? Episodes { get; init; }
}

internal sealed class PgcSeriesSeasonDto
{
    [JsonPropertyName("season_id")]
    public long SeasonId { get; init; }

    [JsonPropertyName("season_title")]
    public string? SeasonTitle { get; init; }

    [JsonPropertyName("cover")]
    public string? Cover { get; init; }

    [JsonPropertyName("badge")]
    public string? Badge { get; init; }
}

/// <summary><c>result</c> of <c>/pgc/player/web/v2/playurl</c>.</summary>
internal sealed class PgcPlayUrlData : BiliPayload
{
    [JsonPropertyName("video_info")]
    public PgcVideoInfoDto? VideoInfo { get; init; }

    [JsonPropertyName("play_check")]
    public PgcPlayCheckDto? PlayCheck { get; init; }

    [JsonPropertyName("play_view_business_info")]
    public PgcPlayBusinessDto? Business { get; init; }

    internal override bool HasContent() => VideoInfo?.HasContent() == true || PlayCheck is not null;
}

/// <summary>The UGC play URL payload plus the PGC-only fields.</summary>
internal sealed class PgcVideoInfoDto : PlayUrlData
{
    [JsonPropertyName("is_preview")]
    public int IsPreview { get; init; }

    [JsonPropertyName("status")]
    public int Status { get; init; }

    [JsonPropertyName("is_drm")]
    public bool IsDrm { get; init; }

    [JsonPropertyName("clip_info_list")]
    public List<PgcClipDto>? Clips { get; init; }
}

internal sealed class PgcClipDto
{
    [JsonPropertyName("start")]
    public int Start { get; init; }

    [JsonPropertyName("end")]
    public int End { get; init; }

    /// <summary><c>CLIP_TYPE_OP</c> or <c>CLIP_TYPE_ED</c>.</summary>
    [JsonPropertyName("clipType")]
    public string? ClipType { get; init; }

    [JsonPropertyName("toastText")]
    public string? ToastText { get; init; }
}

internal sealed class PgcPlayCheckDto
{
    /// <summary><c>PLAY_WHOLE</c>, <c>PLAY_PREVIEW</c> or <c>PLAY_NONE</c>.</summary>
    [JsonPropertyName("play_detail")]
    public string? PlayDetail { get; init; }

    /// <summary>Why nothing may be played, e.g. <c>AREA_LIMIT</c>; absent otherwise.</summary>
    [JsonPropertyName("limit_play_reason")]
    public string? LimitPlayReason { get; init; }
}

internal sealed class PgcPlayBusinessDto
{
    [JsonPropertyName("episode_info")]
    public PgcPlayEpisodeDto? Episode { get; init; }

    [JsonPropertyName("season_info")]
    public PgcPlaySeasonDto? Season { get; init; }

    [JsonPropertyName("user_status")]
    public PgcPlayUserStatusDto? UserStatus { get; init; }
}

internal sealed class PgcPlayEpisodeDto
{
    [JsonPropertyName("ep_id")]
    public long EpisodeId { get; init; }

    [JsonPropertyName("aid")]
    public long Aid { get; init; }

    [JsonPropertyName("bvid")]
    public string? Bvid { get; init; }

    [JsonPropertyName("cid")]
    public long Cid { get; init; }

    [JsonPropertyName("ep_status")]
    public int Status { get; init; }
}

internal sealed class PgcPlaySeasonDto
{
    [JsonPropertyName("season_id")]
    public long SeasonId { get; init; }

    [JsonPropertyName("season_type")]
    public int SeasonType { get; init; }
}

internal sealed class PgcPlayUserStatusDto
{
    [JsonPropertyName("is_login")]
    public int IsLogin { get; init; }

    [JsonPropertyName("vip_info")]
    public PgcVipInfoDto? VipInfo { get; init; }

    [JsonPropertyName("watch_progress")]
    public PgcWatchProgressDto? WatchProgress { get; init; }

    [JsonPropertyName("follow_info")]
    public PgcFollowInfoDto? FollowInfo { get; init; }
}

internal sealed class PgcVipInfoDto
{
    [JsonPropertyName("real_vip")]
    public bool RealVip { get; init; }
}

internal sealed class PgcWatchProgressDto
{
    [JsonPropertyName("last_ep_id")]
    public long LastEpisodeId { get; init; }

    [JsonPropertyName("last_time")]
    public long LastTime { get; init; }
}

internal sealed class PgcFollowInfoDto
{
    [JsonPropertyName("follow")]
    public int Follow { get; init; }

    [JsonPropertyName("follow_status")]
    public int FollowStatus { get; init; }
}
