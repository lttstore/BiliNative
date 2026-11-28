using System.Text.Json.Serialization;

namespace BiliNative.Network.Internal.Json;

internal sealed class HistoryCursorData : BiliPayload
{
    [JsonPropertyName("cursor")]
    public HistoryCursorDto? Cursor { get; init; }

    [JsonPropertyName("list")]
    public List<HistoryItemDto>? List { get; init; }
}

internal sealed class HistorySearchData : BiliPayload
{
    [JsonPropertyName("has_more")]
    public bool HasMore { get; init; }

    [JsonPropertyName("list")]
    public List<HistoryItemDto>? List { get; init; }
}

internal sealed class HistoryCursorDto
{
    [JsonPropertyName("max")]
    public long Max { get; init; }

    [JsonPropertyName("view_at")]
    public long ViewAt { get; init; }

    [JsonPropertyName("business")]
    public string? Business { get; init; }
}

internal sealed class HistoryItemDto
{
    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("cover")]
    public string? Cover { get; init; }

    [JsonPropertyName("author_name")]
    public string? AuthorName { get; init; }

    [JsonPropertyName("author_mid")]
    public long AuthorMid { get; init; }

    [JsonPropertyName("view_at")]
    public long ViewAt { get; init; }

    [JsonPropertyName("progress")]
    public int Progress { get; init; }

    [JsonPropertyName("duration")]
    public int Duration { get; init; }

    [JsonPropertyName("history")]
    public HistoryTargetDto? History { get; init; }
}

internal sealed class HistoryTargetDto
{
    [JsonPropertyName("oid")]
    public long Oid { get; init; }

    [JsonPropertyName("bvid")]
    public string? Bvid { get; init; }

    [JsonPropertyName("cid")]
    public long Cid { get; init; }

    [JsonPropertyName("business")]
    public string? Business { get; init; }
}

internal sealed class FavoriteFolderListData : BiliPayload
{
    [JsonPropertyName("list")]
    public List<FavoriteFolderDto>? List { get; init; }
}

internal sealed class FavoriteFolderDto
{
    [JsonPropertyName("id")]
    public long Id { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("media_count")]
    public int MediaCount { get; init; }
}

internal sealed class FavoriteResourceListData : BiliPayload
{
    [JsonPropertyName("has_more")]
    public bool HasMore { get; init; }

    [JsonPropertyName("medias")]
    public List<FavoriteMediaDto>? Medias { get; init; }
}

internal sealed class FavoriteMediaDto
{
    [JsonPropertyName("id")]
    public long Id { get; init; }

    [JsonPropertyName("type")]
    public int Type { get; init; }

    [JsonPropertyName("bvid")]
    public string? Bvid { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("cover")]
    public string? Cover { get; init; }

    [JsonPropertyName("duration")]
    public int Duration { get; init; }

    [JsonPropertyName("pubtime")]
    public long PubTime { get; init; }

    [JsonPropertyName("fav_time")]
    public long FavTime { get; init; }

    [JsonPropertyName("attr")]
    public int Attr { get; init; }

    [JsonPropertyName("upper")]
    public OwnerDto? Upper { get; init; }

    [JsonPropertyName("cnt_info")]
    public FavoriteCountDto? CntInfo { get; init; }

    [JsonPropertyName("ugc")]
    public FavoriteUgcDto? Ugc { get; init; }
}

internal sealed class FavoriteSubscriptionListData : BiliPayload
{
    [JsonPropertyName("has_more")]
    public bool HasMore { get; init; }

    [JsonPropertyName("list")]
    public List<FavoriteSubscriptionDto>? List { get; init; }
}

internal sealed class FavoriteSubscriptionDto
{
    [JsonPropertyName("id")]
    public long Id { get; init; }

    [JsonPropertyName("type")]
    public int Type { get; init; }

    [JsonPropertyName("state")]
    public int State { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("cover")]
    public string? Cover { get; init; }

    [JsonPropertyName("media_count")]
    public int MediaCount { get; init; }

    [JsonPropertyName("upper")]
    public OwnerDto? Upper { get; init; }
}

internal sealed class FavoriteSeasonData : BiliPayload
{
    [JsonPropertyName("info")]
    public FavoriteSeasonInfoDto? Info { get; init; }

    [JsonPropertyName("medias")]
    public List<FavoriteMediaDto>? Medias { get; init; }
}

internal sealed class FavoriteSeasonInfoDto
{
    [JsonPropertyName("media_count")]
    public int MediaCount { get; init; }
}

internal sealed class FavoriteCountDto
{
    [JsonPropertyName("play")]
    public long Play { get; init; }

    [JsonPropertyName("danmaku")]
    public long Danmaku { get; init; }
}

internal sealed class FavoriteUgcDto
{
    [JsonPropertyName("first_cid")]
    public long FirstCid { get; init; }
}
