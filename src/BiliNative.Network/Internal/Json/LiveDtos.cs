using System.Text.Json.Serialization;

namespace BiliNative.Network.Internal.Json;

internal sealed class LiveAreaListData : BiliPayload
{
    [JsonPropertyName("list")]
    public List<LiveAreaGroupDto>? List { get; init; }

    internal override bool HasContent() => List is not null;
}

internal sealed class LiveAreaGroupDto
{
    [JsonPropertyName("id")]
    public int Id { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("area_list")]
    public List<LiveAreaDto>? Areas { get; init; }
}

internal sealed class LiveAreaDto
{
    [JsonPropertyName("id")]
    public int Id { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("parent_id")]
    public int ParentId { get; init; }
}

internal sealed class LiveRoomListData : BiliPayload
{
    [JsonPropertyName("list")]
    public List<LiveRoomDto>? List { get; init; }

    /// <summary>Only the recommend list reports it; area lists end with a short page.</summary>
    [JsonPropertyName("has_more")]
    public int? HasMore { get; init; }

    internal override bool HasContent() => List is not null;
}

internal sealed class LiveRoomDto
{
    [JsonPropertyName("roomid")]
    public long RoomId { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("uname")]
    public string? UserName { get; init; }

    [JsonPropertyName("face")]
    public string? Face { get; init; }

    [JsonPropertyName("online")]
    public long Online { get; init; }

    [JsonPropertyName("user_cover")]
    public string? UserCover { get; init; }

    [JsonPropertyName("system_cover")]
    public string? SystemCover { get; init; }

    [JsonPropertyName("area_v2_name")]
    public string? AreaName { get; init; }
}
