using System.Text.Json.Serialization;

namespace BiliNative.Network.Internal.Json;

internal sealed class ArchiveRelationData : BiliPayload
{
    [JsonPropertyName("attention")]
    public bool Attention { get; init; }

    [JsonPropertyName("favorite")]
    public bool Favorite { get; init; }

    [JsonPropertyName("like")]
    public bool Like { get; init; }

    [JsonPropertyName("coin")]
    public int Coin { get; init; }
}

/// <summary><c>x/relation/relations</c> answer: <c>data</c> maps each asked mid to its relation.</summary>
internal sealed class RelationsResponse : BiliEnvelope
{
    [JsonPropertyName("code")]
    public int Code { get; init; }

    [JsonPropertyName("message")]
    public string? Message { get; init; }

    [JsonPropertyName("data")]
    public Dictionary<string, RelationDto>? Data { get; init; }

    internal override int GetCode() => Code;

    internal override string? GetMessage() => Message;

    internal override bool HasPayload() => true;
}

internal sealed class RelationDto
{
    [JsonPropertyName("mid")]
    public long Mid { get; init; }

    /// <summary>0: none, 2: following, 6: mutual, 128: blocked.</summary>
    [JsonPropertyName("attribute")]
    public int Attribute { get; init; }
}

/// <summary><c>coin/add</c> answer; <c>data</c> only reports whether the video was liked as well and may be absent.</summary>
internal sealed class CoinAddResponse : BiliEnvelope
{
    [JsonPropertyName("code")]
    public int Code { get; init; }

    [JsonPropertyName("message")]
    public string? Message { get; init; }

    [JsonPropertyName("data")]
    public CoinAddDto? Data { get; init; }

    internal override int GetCode() => Code;

    internal override string? GetMessage() => Message;

    internal override bool HasPayload() => true;
}

internal sealed class CoinAddDto
{
    [JsonPropertyName("like")]
    public bool Like { get; init; }
}

/// <summary><c>archive/like/triple</c> answer: which of the three actions took effect.</summary>
internal sealed class ArchiveTripleData : BiliPayload
{
    [JsonPropertyName("like")]
    public bool Like { get; init; }

    [JsonPropertyName("coin")]
    public bool Coin { get; init; }

    [JsonPropertyName("fav")]
    public bool Fav { get; init; }

    /// <summary>Coins given by this request.</summary>
    [JsonPropertyName("multiply")]
    public int Multiply { get; init; }
}

/// <summary><c>dm/post</c> answer.</summary>
internal sealed class DanmakuPostData : BiliPayload
{
    [JsonPropertyName("dmid")]
    public long Dmid { get; init; }

    [JsonPropertyName("visible")]
    public bool Visible { get; init; }
}

internal sealed class FavoriteFolderStateListData : BiliPayload
{
    [JsonPropertyName("list")]
    public List<FavoriteFolderStateDto>? List { get; init; }
}

internal sealed class FavoriteFolderStateDto
{
    [JsonPropertyName("id")]
    public long Id { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("media_count")]
    public int MediaCount { get; init; }

    /// <summary>Bit 0: private; bit 1: 0 for the default folder.</summary>
    [JsonPropertyName("attr")]
    public int Attr { get; init; }

    /// <summary>1 when the queried resource is in this folder.</summary>
    [JsonPropertyName("fav_state")]
    public int FavState { get; init; }
}
