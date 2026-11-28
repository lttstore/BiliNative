using System.Text.Json.Serialization;

namespace BiliNative.Network.Internal.Json;

/// <summary>PGC envelope <c>{ code, message, result }</c>.</summary>
internal sealed class PgcResponse<T> : BiliEnvelope
    where T : BiliPayload
{
    [JsonPropertyName("code")]
    public int Code { get; init; }

    [JsonPropertyName("message")]
    public string? Message { get; init; }

    [JsonPropertyName("result")]
    public T? Result { get; init; }

    internal override int GetCode() => Code;

    internal override string? GetMessage() => Message;

    internal override bool HasPayload() => Result is not null;
}

internal sealed class PgcTabData : BiliPayload
{
    [JsonPropertyName("has_next")]
    public int HasNext { get; init; }

    [JsonPropertyName("next_cursor")]
    public string? NextCursor { get; init; }

    [JsonPropertyName("modules")]
    public List<PgcModuleDto>? Modules { get; init; }

    internal override bool HasContent() => Modules is not null;
}

internal sealed class PgcModuleDto
{
    [JsonPropertyName("module_id")]
    public long ModuleId { get; init; }

    /// <summary><c>follow</c>, <c>v_card</c>, <c>card</c> or <c>double_feed</c>.</summary>
    [JsonPropertyName("style")]
    public string? Style { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("items")]
    public List<PgcTabItemDto>? Items { get; init; }
}

internal sealed class PgcTabItemDto
{
    [JsonPropertyName("season_id")]
    public long SeasonId { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("cover")]
    public string? Cover { get; init; }

    [JsonPropertyName("desc")]
    public string? Desc { get; init; }

    [JsonPropertyName("link")]
    public string? Link { get; init; }

    [JsonPropertyName("badge_info")]
    public PgcBadgeDto? Badge { get; init; }

    [JsonPropertyName("bottom_right_badge")]
    public PgcCornerBadgeDto? BottomRightBadge { get; init; }

    [JsonPropertyName("new_ep")]
    public PgcNewEpisodeDto? NewEpisode { get; init; }

    [JsonPropertyName("stat")]
    public PgcTabStatDto? Stat { get; init; }
}

internal sealed class PgcBadgeDto
{
    [JsonPropertyName("text")]
    public string? Text { get; init; }

    [JsonPropertyName("img")]
    public string? Img { get; init; }

    [JsonPropertyName("bg_color")]
    public string? BgColor { get; init; }

    [JsonPropertyName("bg_color_night")]
    public string? BgColorNight { get; init; }
}

internal sealed class PgcCornerBadgeDto
{
    [JsonPropertyName("text")]
    public string? Text { get; init; }

    [JsonPropertyName("text_color")]
    public string? TextColor { get; init; }
}

internal sealed class PgcNewEpisodeDto
{
    [JsonPropertyName("index_show")]
    public string? IndexShow { get; init; }
}

internal sealed class PgcTabStatDto
{
    [JsonPropertyName("follow_view")]
    public string? FollowView { get; init; }
}
