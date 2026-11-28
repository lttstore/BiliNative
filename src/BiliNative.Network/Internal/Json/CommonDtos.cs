using System.Text.Json;
using System.Text.Json.Serialization;

namespace BiliNative.Network.Internal.Json;

/// <summary>Base of every response envelope so the transport can check codes without knowing the payload type.</summary>
internal abstract class BiliEnvelope
{
    internal abstract int GetCode();

    internal abstract string? GetMessage();

    /// <summary>True when the server answered code 0 but only issued a <c>v_voucher</c> challenge instead of data.</summary>
    internal virtual bool IsVoucherChallenge() => false;

    /// <summary>True when a successful response carries the expected payload.</summary>
    internal abstract bool HasPayload();
}

/// <summary>Base of every <c>data</c> payload.</summary>
internal abstract class BiliPayload
{
    [JsonPropertyName("v_voucher")]
    public string? VVoucher { get; init; }

    internal virtual bool HasContent() => true;
}

/// <summary>Standard <c>{ code, message, ttl, data }</c> envelope.</summary>
internal sealed class BiliResponse<T> : BiliEnvelope
    where T : BiliPayload
{
    [JsonPropertyName("code")]
    public int Code { get; init; }

    [JsonPropertyName("message")]
    public string? Message { get; init; }

    [JsonPropertyName("data")]
    public T? Data { get; init; }

    internal override int GetCode() => Code;

    internal override string? GetMessage() => Message;

    internal override bool IsVoucherChallenge() => Data is { } data && !string.IsNullOrEmpty(data.VVoucher) && !data.HasContent();

    internal override bool HasPayload() => Data is not null;
}

internal sealed class OwnerDto
{
    [JsonPropertyName("mid")]
    public long Mid { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("face")]
    public string? Face { get; init; }
}

internal sealed class DimensionDto
{
    [JsonPropertyName("width")]
    public int Width { get; init; }

    [JsonPropertyName("height")]
    public int Height { get; init; }

    [JsonPropertyName("rotate")]
    public int Rotate { get; init; }
}

internal sealed class SpiData : BiliPayload
{
    [JsonPropertyName("b_3")]
    public string? Buvid3 { get; init; }

    [JsonPropertyName("b_4")]
    public string? Buvid4 { get; init; }
}

internal sealed class WebTicketData : BiliPayload
{
    [JsonPropertyName("ticket")]
    public string? Ticket { get; init; }

    [JsonPropertyName("created_at")]
    public long CreatedAt { get; init; }

    [JsonPropertyName("ttl")]
    public long Ttl { get; init; }

    [JsonPropertyName("nav")]
    public WebTicketNavDto? Nav { get; init; }
}

internal sealed class WebTicketNavDto
{
    [JsonPropertyName("img")]
    public string? Img { get; init; }

    [JsonPropertyName("sub")]
    public string? Sub { get; init; }
}

internal sealed class NavData : BiliPayload
{
    [JsonPropertyName("isLogin")]
    public bool IsLogin { get; init; }

    [JsonPropertyName("mid")]
    public long Mid { get; init; }

    [JsonPropertyName("uname")]
    public string? Uname { get; init; }

    [JsonPropertyName("face")]
    public string? Face { get; init; }

    [JsonPropertyName("money")]
    public double Money { get; init; }

    [JsonPropertyName("vipStatus")]
    public int VipStatus { get; init; }

    /// <summary>Membership expiry in Unix milliseconds; 0 when the account never had one.</summary>
    [JsonPropertyName("vipDueDate")]
    public long VipDueDate { get; init; }

    [JsonPropertyName("level_info")]
    public NavLevelDto? LevelInfo { get; init; }

    [JsonPropertyName("wallet")]
    public NavWalletDto? Wallet { get; init; }

    [JsonPropertyName("wbi_img")]
    public WbiImgDto? WbiImg { get; init; }
}

internal sealed class NavLevelDto
{
    [JsonPropertyName("current_level")]
    public int CurrentLevel { get; init; }
}

internal sealed class NavWalletDto
{
    [JsonPropertyName("bcoin_balance")]
    public double BcoinBalance { get; init; }
}

internal sealed class NavStatData : BiliPayload
{
    [JsonPropertyName("following")]
    public long Following { get; init; }

    [JsonPropertyName("follower")]
    public long Follower { get; init; }

    [JsonPropertyName("dynamic_count")]
    public long DynamicCount { get; init; }
}

internal sealed class LoginQrGenerateData : BiliPayload
{
    [JsonPropertyName("url")]
    public string? Url { get; init; }

    [JsonPropertyName("qrcode_key")]
    public string? QrcodeKey { get; init; }
}

internal sealed class LoginQrPollData : BiliPayload
{
    /// <summary>0 confirmed, 86101 not scanned, 86090 scanned but not confirmed, 86038 expired.</summary>
    [JsonPropertyName("code")]
    public int Code { get; init; }

    [JsonPropertyName("message")]
    public string? Message { get; init; }
}

internal sealed class WbiImgDto
{
    [JsonPropertyName("img_url")]
    public string? ImgUrl { get; init; }

    [JsonPropertyName("sub_url")]
    public string? SubUrl { get; init; }
}

/// <summary>Search suggest envelope: <c>{ code, result }</c>; <c>result</c> may be an object or an empty array.</summary>
internal sealed class SuggestResponse : BiliEnvelope
{
    [JsonPropertyName("code")]
    public int Code { get; init; }

    [JsonPropertyName("msg")]
    public string? Msg { get; init; }

    [JsonPropertyName("result")]
    public JsonElement Result { get; init; }

    internal override int GetCode() => Code;

    internal override string? GetMessage() => Msg;

    internal override bool HasPayload() => true;
}

/// <summary>Bare <c>{ code, message }</c> envelope that binary endpoints return instead of their body on failure.</summary>
internal sealed class StatusResponse : BiliEnvelope
{
    [JsonPropertyName("code")]
    public int Code { get; init; }

    [JsonPropertyName("message")]
    public string? Message { get; init; }

    internal override int GetCode() => Code;

    internal override string? GetMessage() => Message;

    internal override bool HasPayload() => true;
}
