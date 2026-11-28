using System.Text.Json.Serialization;

namespace BiliNative.Network.Session;

/// <summary>
/// Anonymous web device identity plus cached web tokens. Persisted so the buvid stays stable across launches.
/// Contains no account credentials; SESSDATA / bili_jct are deliberately not part of this record.
/// </summary>
public sealed record DeviceIdentity
{
    /// <summary>Schema version of the persisted file.</summary>
    [JsonPropertyName("version")]
    public int Version { get; init; } = 1;

    [JsonPropertyName("buvid3")]
    public required string Buvid3 { get; init; }

    [JsonPropertyName("buvid4")]
    public string? Buvid4 { get; init; }

    /// <summary>Unix seconds when the buvid3 was issued (cookie <c>b_nut</c>).</summary>
    [JsonPropertyName("b_nut")]
    public long BNut { get; init; }

    /// <summary>Client-generated device UUID (cookie <c>_uuid</c>).</summary>
    [JsonPropertyName("uuid")]
    public required string Uuid { get; init; }

    /// <summary>Browser fingerprint hash (cookie <c>buvid_fp</c>).</summary>
    [JsonPropertyName("buvid_fp")]
    public required string BuvidFp { get; init; }

    /// <summary>WebGL renderer string reported in <c>dm_cover_img_str</c>; fixed per device like a real browser.</summary>
    [JsonPropertyName("webgl_renderer")]
    public required string WebGlRenderer { get; init; }

    [JsonPropertyName("created_at")]
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>Cached bili_ticket JWT.</summary>
    [JsonPropertyName("bili_ticket")]
    public string? BiliTicket { get; init; }

    /// <summary>Unix seconds when <see cref="BiliTicket"/> expires.</summary>
    [JsonPropertyName("bili_ticket_expires")]
    public long BiliTicketExpires { get; init; }

    /// <summary>Cached WBI img_key.</summary>
    [JsonPropertyName("wbi_img_key")]
    public string? WbiImgKey { get; init; }

    /// <summary>Cached WBI sub_key.</summary>
    [JsonPropertyName("wbi_sub_key")]
    public string? WbiSubKey { get; init; }

    /// <summary>When the WBI keys were fetched.</summary>
    [JsonPropertyName("wbi_fetched_at")]
    public DateTimeOffset WbiKeysFetchedAt { get; init; }
}
