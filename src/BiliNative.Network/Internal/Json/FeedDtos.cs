using System.Text.Json;
using System.Text.Json.Serialization;

namespace BiliNative.Network.Internal.Json;

internal sealed class HomeFeedData : BiliPayload
{
    [JsonPropertyName("item")]
    public List<HomeFeedItemDto>? Items { get; init; }

    internal override bool HasContent() => Items is not null;
}

internal sealed class HomeFeedItemDto
{
    [JsonPropertyName("id")]
    public long Id { get; init; }

    [JsonPropertyName("bvid")]
    public string? Bvid { get; init; }

    [JsonPropertyName("cid")]
    public long Cid { get; init; }

    [JsonPropertyName("goto")]
    public string? Goto { get; init; }

    [JsonPropertyName("uri")]
    public string? Uri { get; init; }

    [JsonPropertyName("pic")]
    public string? Pic { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("duration")]
    public int Duration { get; init; }

    [JsonPropertyName("pubdate")]
    public long PubDate { get; init; }

    [JsonPropertyName("owner")]
    public OwnerDto? Owner { get; init; }

    [JsonPropertyName("stat")]
    public CardStatDto? Stat { get; init; }

    [JsonPropertyName("is_followed")]
    public int IsFollowed { get; init; }

    [JsonPropertyName("rcmd_reason")]
    public RcmdReasonDto? RcmdReason { get; init; }

    /// <summary>Non-null for promoted (ad) entries.</summary>
    [JsonPropertyName("business_info")]
    public JsonElement? BusinessInfo { get; init; }
}

internal sealed class CardStatDto
{
    [JsonPropertyName("view")]
    public long View { get; init; }

    [JsonPropertyName("danmaku")]
    public long Danmaku { get; init; }

    [JsonPropertyName("like")]
    public long Like { get; init; }
}

internal sealed class RcmdReasonDto
{
    [JsonPropertyName("reason_type")]
    public int ReasonType { get; init; }

    [JsonPropertyName("content")]
    public string? Content { get; init; }
}
