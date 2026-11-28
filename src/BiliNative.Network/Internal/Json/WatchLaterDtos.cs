using System.Text.Json.Serialization;

namespace BiliNative.Network.Internal.Json;

internal sealed class WatchLaterData : BiliPayload
{
    [JsonPropertyName("count")]
    public int Count { get; init; }

    [JsonPropertyName("list")]
    public List<WatchLaterItemDto>? List { get; init; }

    internal override bool HasContent() => List is not null;
}

internal sealed class WatchLaterItemDto
{
    [JsonPropertyName("aid")]
    public long Aid { get; init; }

    [JsonPropertyName("bvid")]
    public string? Bvid { get; init; }

    [JsonPropertyName("cid")]
    public long Cid { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("pic")]
    public string? Pic { get; init; }

    [JsonPropertyName("duration")]
    public int Duration { get; init; }

    [JsonPropertyName("pubdate")]
    public long PubDate { get; init; }

    [JsonPropertyName("add_at")]
    public long AddAt { get; init; }

    [JsonPropertyName("progress")]
    public int Progress { get; init; }

    [JsonPropertyName("owner")]
    public OwnerDto? Owner { get; init; }

    [JsonPropertyName("stat")]
    public CardStatDto? Stat { get; init; }
}
