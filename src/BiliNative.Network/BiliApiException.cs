using System.Net;

namespace BiliNative.Network;

/// <summary>Well-known bilibili response codes plus library-specific codes for transport failures.</summary>
public static class BiliErrorCodes
{
    /// <summary>Request rejected by risk control (bad/missing WBI signature, suspicious fingerprint, voucher challenge).</summary>
    public const int RiskControl = -352;

    /// <summary>Request intercepted by the security gateway (also surfaced as HTTP 412).</summary>
    public const int RequestIntercepted = -412;

    /// <summary>Account not logged in.</summary>
    public const int NotLoggedIn = -101;

    /// <summary>Request error / bad parameters.</summary>
    public const int BadRequest = -400;

    /// <summary>Access denied.</summary>
    public const int AccessDenied = -403;

    /// <summary>Content does not exist.</summary>
    public const int NotFound = -404;

    /// <summary>Requests too frequent; back off for a while (not retried automatically).</summary>
    public const int TooFrequent = -799;

    /// <summary>Request rate limit exceeded (not retried automatically).</summary>
    public const int RateLimited = -509;

    /// <summary>Video is not visible (removed, under review or region restricted).</summary>
    public const int VideoInvisible = 62002;

    /// <summary>Video is under review.</summary>
    public const int VideoUnderReview = 62004;

    /// <summary>
    /// A PGC episode may not be played at all, e.g. outside its licensed region. The legacy endpoint answers this
    /// code with 抱歉您所在地区不可观看！; <see cref="Apis.PgcApi.GetPlayUrlAsync"/> raises it with the server's
    /// <c>limit_play_reason</c> (such as <c>AREA_LIMIT</c>) as the message.
    /// </summary>
    public const int PgcPlaybackDenied = -10403;

    /// <summary>The response body could not be parsed or lacked the expected payload (library-specific).</summary>
    public const int InvalidResponse = -900001;
}

/// <summary>
/// Raised when bilibili rejects a request. <see cref="Code"/> is the bilibili <c>code</c> field when the body was
/// JSON; for a non-JSON HTTP failure it is the negated HTTP status (HTTP 412 therefore maps to -412).
/// </summary>
public sealed class BiliApiException : Exception
{
    public BiliApiException(int code, string? biliMessage, string endpoint, HttpStatusCode? httpStatus = null, Exception? innerException = null)
        : base(FormatMessage(code, biliMessage, endpoint, httpStatus), innerException)
    {
        Code = code;
        BiliMessage = biliMessage ?? string.Empty;
        Endpoint = endpoint;
        HttpStatus = httpStatus;
    }

    /// <summary>bilibili <c>code</c>, or the negated HTTP status for non-JSON failures.</summary>
    public int Code { get; }

    /// <summary>bilibili <c>message</c> as returned by the server (may be empty).</summary>
    public string BiliMessage { get; }

    /// <summary>Request path that failed, without query string.</summary>
    public string Endpoint { get; }

    /// <summary>HTTP status of the response when known.</summary>
    public HttpStatusCode? HttpStatus { get; }

    /// <summary>True for -352 / -412 / HTTP 412, i.e. failures that a fresh session may fix.</summary>
    public bool IsRiskControl =>
        Code is BiliErrorCodes.RiskControl or BiliErrorCodes.RequestIntercepted ||
        HttpStatus == HttpStatusCode.PreconditionFailed;

    private static string FormatMessage(int code, string? biliMessage, string endpoint, HttpStatusCode? httpStatus)
    {
        var status = httpStatus is { } s ? $" (HTTP {(int)s})" : string.Empty;
        var text = string.IsNullOrEmpty(biliMessage) ? string.Empty : $": {biliMessage}";
        return $"bilibili {endpoint} returned {code}{status}{text}";
    }
}
